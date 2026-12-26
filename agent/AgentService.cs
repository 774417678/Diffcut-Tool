using System;
using System.IO;
using System.Text;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Collections.Generic;

internal sealed class AgentService {
    public string Address {get;set;}
    public string Protocol {get;set;}
    public string Model {get;set;}
    public string Key {get;set;}
    public string Reasoning {get;set;}
    public int ContextTokens {get;set;}
    const int DefaultContextTokens=128000;
    const string ToolName="dctool";
    const string ToolDescription="执行 Diffcut Tool 本地游戏库操作。添加游戏优先用 library_add，需用户在本地选择并确认。如需查看能力，参照系统提示词。一次只调用一个动作。";
    const string CliName="dctool_cli";
    const string CliDescription="运行一条 DCTool 命令行。用 dctool help 列出命令。示例 dctool library add、dctool library find --query Unity。";
    static readonly object CliSchema=new {
        type="object",properties=new {command=new {type="string",description="以 dctool 开头的一条命令"}},
        required=new[]{"command"},additionalProperties=false
    };
    bool textOnly;
    static readonly object ToolSchema=new {
        type="object",
        properties=new {
            action=new {type="string",@enum=new[]{"library_add","queue_import","queue","queue_plan","queue_run","queue_status","queue_remove","queue_interrupt",
                "stats","find","selected","refresh","search","select","settings","compress","repack","restore","export","delete","rename","icon",
                "reveal","shortcut","translation","release_ntfs","launch"}},
            ids=new {type="array",items=new {type="integer"},description="本轮查询给出的游戏或队列 ID"},
            query=new {type="string",description="游戏库搜索关键字"},
            offset=new {type="integer",description="从 0 开始的分页游标"},
            mode=new {type="string",@enum=new[]{"copy","compress","preview"},description="原样、压缩或 Unity 预估。library_add 默认原样"},
            path=new {type="string",description="用户当前明确给出的本地游戏目录或 EXE。没有时留空，打开选择器"}
        },required=new[]{"action"},additionalProperties=false
    };
    const int ResponseLimit=2097152;
    static readonly string Config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Diffcut Tool","agent.dat");
    static readonly HttpClient Client=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false}) {
        Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=ResponseLimit
    };
    internal static AgentService Load() {
        if(!File.Exists(Config))return null;
        byte[] data=ProtectedData.Unprotect(File.ReadAllBytes(Config),null,DataProtectionScope.CurrentUser);
        return new JavaScriptSerializer().Deserialize<AgentService>(Encoding.UTF8.GetString(data));
    }
    internal Uri Endpoint() {
        Uri uri;
        if(!Uri.TryCreate(Address,UriKind.Absolute,out uri) || uri.UserInfo!="" || uri.Fragment!="" ||
            !(uri.Scheme=="https" || uri.Scheme=="http" && uri.IsLoopback))
            throw new ArgumentException("请输入 HTTPS 地址，本机服务可用 HTTP。");
        if(String.IsNullOrWhiteSpace(Key)||String.IsNullOrWhiteSpace(Model)||Key.Contains("\r")||Key.Contains("\n"))
            throw new ArgumentException("请填写模型和 API Key。");
        var b=new UriBuilder(uri);
        var path=b.Path.TrimEnd('/');
        if(path=="" || path.EndsWith("/v1",StringComparison.OrdinalIgnoreCase))
            b.Path=(path==""?"/v1":path)+(Protocol=="Anthropic"?"/messages":"/chat/completions");
        return b.Uri;
    }
    internal void Save() {
        Endpoint();
        if(ContextTokens!=0 && (ContextTokens<4096 || ContextTokens>2000000))
            throw new ArgumentException("上下文须留空或填写 4,096 至 2,000,000 之间的整数。");
        if(!String.IsNullOrEmpty(Reasoning) && Reasoning!="none" && Reasoning!="low" && Reasoning!="medium" && Reasoning!="high")
            throw new ArgumentException("请选择有效的思考强度。");
        Directory.CreateDirectory(Path.GetDirectoryName(Config));
        var bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
        string tmp=Config+Guid.NewGuid().ToString("N");
        try {
            File.WriteAllBytes(tmp,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            if(File.Exists(Config))File.Replace(tmp,Config,null);else File.Move(tmp,Config);
        } finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    Dictionary<string,object> RequestBody(string prompt,List<object> history,int previousMessages,JavaScriptSerializer json,bool nativeTools) {
        bool claude=Protocol=="Anthropic";
        bool openAiReasoning=!claude && System.Text.RegularExpressions.Regex.IsMatch(Model,@"^(gpt-5(?:$|[.\-])|o[1-9](?:$|-))",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        int window=ContextTokens==0?DefaultContextTokens:ContextTokens;
        int output=Math.Min(window/8,openAiReasoning && Reasoning!="none"?8192:2048);
        const string detail="\n# 详细操作手册\n";
        int split=prompt.IndexOf(detail,StringComparison.Ordinal);
        if(split>=0 && Encoding.UTF8.GetByteCount(prompt)+8192>window) {
            int state=prompt.LastIndexOf("\n当前状态：",StringComparison.Ordinal);
            prompt=prompt.Substring(0,split)+(state>split?prompt.Substring(state):"");
        }
        var body=new Dictionary<string,object>{{"model",Model},{"stream",true}};
        if(nativeTools)body.Add("tools",new[]{Tool(claude,ToolName,ToolDescription,ToolSchema),Tool(claude,CliName,CliDescription,CliSchema)});
        if(claude) {
            body.Add("system",prompt);
            if(Reasoning=="none")body.Add("thinking",new {type="disabled"});
            else if(!String.IsNullOrEmpty(Reasoning)) {
                int budget=Reasoning=="high"?8192:Reasoning=="medium"?4096:1024;
                output=Math.Min(window/2,budget+2048);
                bool adaptive=System.Text.RegularExpressions.Regex.IsMatch(Model,@"^claude-(opus|sonnet)-4-(?:[6-9]|[1-9][0-9]+)(?:$|-)",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if(adaptive) {
                    body.Add("thinking",new {type="adaptive"});
                    body.Add("output_config",new {effort=Reasoning});
                } else body.Add("thinking",new {type="enabled",budget_tokens=Math.Min(budget,output-1024)});
            }
        } else if(!String.IsNullOrEmpty(Reasoning))body.Add("reasoning_effort",Reasoning);
        body.Add(openAiReasoning?"max_completion_tokens":"max_tokens",output);
        var messages=new List<object>();
        if(!claude)messages.Add(new {role="system",content=prompt});
        body.Add("messages",messages);
        // The configured provider may use any tokenizer. UTF-8 source bytes give a conservative local budget.
        int remaining=window-output-Encoding.UTF8.GetByteCount(json.Serialize(body))-32;
        int first=0;
        for(int i=history.Count-1;i>=0;i--) {
            remaining-=Encoding.UTF8.GetByteCount(json.Serialize(history[i]))+8;
            if(remaining>=0)continue;
            if(i>=previousMessages)throw new IOException("当前问题或工具结果超过上下文设置。请缩短问题或在 API 配置中增大上下文。");
            first=(i/2+1)*2;
            break;
        }
        messages.AddRange(history.GetRange(first,history.Count-first));
        if(first>0)history.RemoveRange(0,first);
        return body;
    }
    internal async Task<string> Ask(string prompt,List<object> history,int previousMessages,CancellationToken token,Action<string> onText) {
        bool nativeTools=!textOnly && (ContextTokens==0 || ContextTokens>=8192);
        int removed;
        try {return await Receive(prompt,history,previousMessages,token,onText,nativeTools);}
        catch(ToolsRejectedException error) {removed=error.Removed;}
        string result=await Receive(prompt,history,previousMessages-removed,token,onText,false);
        textOnly=true;
        return result;
    }
    async Task<string> Receive(string prompt,List<object> history,int previousMessages,CancellationToken token,Action<string> onText,bool nativeTools) {
        bool claude=Protocol=="Anthropic";
        var json=new JavaScriptSerializer();
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
        using(var req=new HttpRequestMessage(HttpMethod.Post,Endpoint())) {
            int count=history.Count;
            var body=RequestBody(prompt,history,previousMessages,json,nativeTools);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            req.Headers.Accept.ParseAdd("text/event-stream");
            req.Headers.Accept.ParseAdd("application/json");
            if(claude) {
                req.Headers.Add("x-api-key",Key);
                req.Headers.Add("anthropic-version","2023-06-01");
            } else req.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",Key);
            req.Content=new StringContent(json.Serialize(body),Encoding.UTF8,"application/json");
            using(var response=await Client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,deadline.Token))
            using(deadline.Token.Register(response.Dispose)) {
                if(nativeTools && ((int)response.StatusCode==400 || (int)response.StatusCode==422))
                    throw new ToolsRejectedException(count-history.Count);
                if(!response.IsSuccessStatusCode)throw new IOException("服务返回 HTTP "+(int)response.StatusCode+"，请检查地址、协议、模型、密钥和思考强度。");
                var output=new Output(onText);
                try {
                    using(var reader=new StreamReader(await response.Content.ReadAsStreamAsync(),Encoding.UTF8)) {
                        var media=response.Content.Headers.ContentType;
                        if(media!=null && String.Equals(media.MediaType,"text/event-stream",StringComparison.OrdinalIgnoreCase))
                            await ReadEvents(reader,json,output,claude);
                        else await ReadJson(reader,json,output,claude);
                    }
                } catch(Exception) {
                    deadline.Token.ThrowIfCancellationRequested();
                    throw;
                }
                deadline.Token.ThrowIfCancellationRequested();
                return output.Result(json);
            }
        }
    }
    sealed class ToolsRejectedException:Exception {
        internal readonly int Removed;
        internal ToolsRejectedException(int removed) {Removed=removed;}
    }
    static void OpenAiMessage(Message message,Output output) {
        if(message==null)return;
        if(message.tool_calls!=null && message.tool_calls.Length>0) {
            var call=message.tool_calls[0];
            if(call.index==0 && call.function!=null) {
                if(!String.IsNullOrEmpty(call.function.name))output.StartTool(call.function.name,0,null);
                output.ToolPart(0,call.function.arguments);
            }
        }
        output.Append(message.content);
    }
    static void AnthropicBlock(Reply block,int index,Output output) {
        if(block==null)return;
        if(block.type=="tool_use")output.StartTool(block.name,index,block.input);
        else if(block.type==null || block.type=="text")output.Append(block.text);
    }
    static async Task ReadEvents(StreamReader reader,JavaScriptSerializer json,Output output,bool claude) {
        var data=new StringBuilder();
        bool finished=false;
        for(;;) {
            string line=await reader.ReadLineAsync();
            if(String.IsNullOrEmpty(line)) {
                if(data.Length>0) {
                    string payload=data.ToString();
                    data.Clear();
                    if(payload=="[DONE]")return;
                    var item=json.Deserialize<Reply>(payload);
                    if(item!=null) {
                        if(item.type=="error" || item.error!=null)throw new IOException("服务在输出期间返回错误。");
                        if(claude) {
                            if(item.type=="content_block_start")AnthropicBlock(item.content_block,item.index,output);
                            if(item.type=="content_block_delta" && item.delta!=null) {
                                if(item.delta.type=="text_delta")output.Append(item.delta.text);
                                if(item.delta.type=="input_json_delta")output.ToolPart(item.index,item.delta.partial_json);
                            }
                            if(item.type=="message_stop")return;
                        } else if(item.choices!=null && item.choices.Length>0) {
                            var choice=item.choices[0];
                            OpenAiMessage(choice.delta,output);
                            finished|=!String.IsNullOrEmpty(choice.finish_reason);
                        }
                    }
                }
                if(line==null)break;
            } else if(line.StartsWith("data:",StringComparison.Ordinal)) {
                if(data.Length>0)data.Append('\n');
                int offset=line.Length>5 && line[5]==' '?6:5;
                data.Append(line,offset,line.Length-offset);
                if(data.Length>ResponseLimit)throw new IOException("服务响应超出大小限制。");
            }
        }
        if(!finished)throw new IOException("流式输出中断，请重试。");
    }
    static async Task ReadJson(StreamReader reader,JavaScriptSerializer json,Output output,bool claude) {
        var data=new StringBuilder();
        var buffer=new char[4096];
        int count;
        while((count=await reader.ReadAsync(buffer,0,buffer.Length))>0) {
            if(data.Length+count>ResponseLimit)throw new IOException("服务响应超出大小限制。");
            data.Append(buffer,0,count);
        }
        var item=json.Deserialize<Reply>(data.ToString());
        if(item==null)return;
        if(item.error!=null)throw new IOException("服务返回请求错误，请检查模型和思考强度。");
        if(claude && item.content!=null) {
            for(int i=0;i<item.content.Length;i++)AnthropicBlock(item.content[i],i,output);
        } else if(!claude && item.choices!=null && item.choices.Length>0 && item.choices[0].message!=null)
            OpenAiMessage(item.choices[0].message,output);
    }
    static object Tool(bool claude,string name,string description,object schema) {
        return claude?(object)new {name,description,input_schema=schema}:
            new {type="function",function=new {name,description,parameters=schema}};
    }
    sealed class Output {
        readonly StringBuilder Text=new StringBuilder(),arguments=new StringBuilder();
        int toolIndex=-1;
        string toolName;
        object initial;
        internal void StartTool(string name,int index,object input) {
            if(toolIndex>=0)return;
            toolName=name;toolIndex=index;initial=input;
        }
        internal void ToolPart(int index,string part) {
            if(index!=toolIndex || String.IsNullOrEmpty(part))return;
            if(arguments.Length+part.Length>16384)throw new IOException("游戏库工具参数过长。");
            arguments.Append(part);
        }
        internal string Result(JavaScriptSerializer json) {
            if(toolIndex>=0) {
                if(toolName!=ToolName && toolName!=CliName)throw new IOException("服务返回了未注册的游戏库工具。");
                var command=(arguments.Length>0?json.DeserializeObject(arguments.ToString()):initial) as Dictionary<string,object>;
                object line;
                if(toolName==CliName && command!=null && command.TryGetValue("command",out line) && line is string)
                    return json.Serialize(new {action="cli",command=(string)line});
                if(toolName==ToolName && command!=null && command.ContainsKey("action"))return json.Serialize(command);
                throw new IOException("服务返回了不完整的工具参数。");
            }
            if(Text.Length==0)throw new IOException("没有收到文本，请检查接口协议和模型输出设置。");
            return Text.ToString();
        }
        readonly Action<string> onText;
        bool decided,buffered;
        internal Output(Action<string> onText) {this.onText=onText;}
        internal void Append(string part) {
            if(String.IsNullOrEmpty(part))return;
            if(Text.Length+part.Length>ResponseLimit)throw new IOException("服务响应超出大小限制。");
            Text.Append(part);
            if(!decided) {
                int i=0;
                while(i<Text.Length && Char.IsWhiteSpace(Text[i]))i++;
                if(i==Text.Length)return;
                // JSON actions and fenced responses are parsed after receipt to keep tool data out of the chat.
                buffered=Text[i]=='{' || Text[i]=='`';
                decided=true;
                part=Text.ToString(i,Text.Length-i);
            }
            if(!buffered && onText!=null)onText(part);
        }
    }
    class Reply {
        public string type {get;set;}
        public Reply[] content {get;set;}
        public Reply content_block {get;set;}
        public Reply delta {get;set;}
        public string text {get;set;}
        public Choice[] choices {get;set;}
        public object error {get;set;}
        public int index {get;set;}
        public string name {get;set;}
        public object input {get;set;}
        public string partial_json {get;set;}
    }
    class Choice {
        public Message message {get;set;}
        public Message delta {get;set;}
        public string finish_reason {get;set;}
    }
    class Message {public string content {get;set;}public ToolCall[] tool_calls {get;set;}}
    class ToolCall {public int index {get;set;}public ToolFunction function {get;set;}}
    class ToolFunction {public string name {get;set;}public string arguments {get;set;}}

    internal static string Prompt() {
        using(var stream=typeof(AgentService).Assembly.GetManifestResourceStream("AgentPrompt.txt"))
        using(var reader=new StreamReader(stream))return reader.ReadToEnd();
    }
}
