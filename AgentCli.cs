using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal static class AgentCli {
    sealed class Command {
        internal readonly string Name, Action, Usage, Description;
        internal Command(string name,string action,string usage,string description) {
            Name=name;Action=action;Usage=usage;Description=description;
        }
    }
    static readonly Command[] Commands={
        new Command("help","help","","列出可用命令"),
        new Command("library add","library_add","[--path PATH | --ids IDS] [--mode copy|compress]","从文件夹、EXE 或队列原样或压缩入库"),
        new Command("library list","find","[--offset N]","分页查看游戏库"),
        new Command("library find","find","--query TEXT [--offset N]","按名称、引擎或格式查找"),
        new Command("library stats","stats","","按引擎和格式统计"),
        new Command("library selected","selected","[--offset N]","查看主窗口当前选择"),
        new Command("library inspect","inspect","--ids IDS","查看游戏入口、格式与压缩信息"),
        new Command("library refresh","refresh","","重新扫描游戏库"),
        new Command("library select","select","--ids IDS","在主窗口选择游戏"),
        new Command("library filter","search","[--query TEXT]","设置主窗口搜索词，省略则清空"),
        new Command("queue add","queue_import","[--path PATH]","导入到待处理队列"),
        new Command("queue list","queue","[--offset N]","分页查看队列及处理能力"),
        new Command("queue plan","queue_plan","--ids IDS --mode copy|compress|preview","查看计划与当前压缩选项"),
        new Command("queue run","queue_run","--ids IDS --mode copy|compress|preview","确认后启动指定任务"),
        new Command("queue status","queue_status","","查看批次和条目状态"),
        new Command("queue remove","queue_remove","--ids IDS","确认后从队列移除条目"),
        new Command("queue stop","queue_interrupt","","确认后请求停止当前任务"),
        new Command("game launch","launch","--ids IDS","确认后启动单个游戏"),
        new Command("game folder","reveal","--ids IDS","打开单个游戏的文件夹"),
        new Command("game shortcut","shortcut","--ids IDS","为单个游戏创建快捷方式"),
        new Command("game rename","rename","--ids IDS","打开单个游戏的原生改名对话框"),
        new Command("game icon","icon","--ids IDS","打开单个游戏的原生图标编辑"),
        new Command("game compress","compress","--ids IDS","打开单个游戏的原生启用压缩流程"),
        new Command("game repack","repack","--ids IDS","打开单个游戏的原生重打包流程"),
        new Command("game restore","restore","--ids IDS","打开单个游戏的共享运行库恢复流程"),
        new Command("game translation","translation","--ids IDS","打开单个游戏的本地翻译管理"),
        new Command("game release-ntfs","release_ntfs","--ids IDS","打开单个游戏的 NTFS 解除压缩流程"),
        new Command("game export","export","--ids IDS","打开游戏导出流程"),
        new Command("game delete","delete","--ids IDS","打开原生删除确认"),
        new Command("settings show","state","","读取当前版本、库状态与有效处理选项"),
        new Command("settings open","settings","","打开原生设置窗口"),
        new Command("diagnose","diagnose","","检查当前库、运行库和处理环境")
    };

    internal static object Help() {
        return new {
            usage="dctool <命令> [选项]；每次一条。路径或搜索词有空格时加双引号。IDS 为查询结果中的数字，以逗号分隔。省略添加路径时打开本地选择器。",
            commands=Commands.Select(c=>new {command=("dctool "+c.Name+" "+c.Usage).TrimEnd(),description=c.Description}).ToArray()
        };
    }

    internal static AgentCommand Parse(string line) {
        List<string> words=Split(line);
        if(words.Count==0 || words[0]!="dctool")throw new FormatException("命令应以 dctool 开头，可用 dctool help 查看用法。");
        var spec=Commands.FirstOrDefault(c=>Matches(c,words));
        if(spec==null)throw new FormatException("未知命令，可用 dctool help 查看用法。");
        int start=spec.Name.Contains(" ")?3:2;
        var options=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int i=start;i<words.Count;i+=2) {
            string key=words[i];
            if(i+1==words.Count || words[i+1].StartsWith("--",StringComparison.Ordinal) ||
               options.ContainsKey(key) || !key.StartsWith("--",StringComparison.Ordinal) ||
               !spec.Usage.Contains(key+" "))throw new FormatException("参数缺失、重复或不适用于此命令。用法：dctool "+spec.Name+" "+spec.Usage);
            options.Add(key,words[i+1]);
        }
        foreach(string key in new[]{"--ids","--mode","--query"})
            if(spec.Usage.Split('[')[0].Split(' ').Contains(key) && !options.ContainsKey(key))
                throw new FormatException("缺少参数 "+key+"。用法：dctool "+spec.Name+" "+spec.Usage);
        var command=new AgentCommand {action=spec.Action};
        string path,query,mode,offset,ids;
        options.TryGetValue("--path",out path);
        options.TryGetValue("--query",out query);
        options.TryGetValue("--mode",out mode);
        command.path=path;command.query=query;command.mode=mode;
        if(path!=null && String.IsNullOrWhiteSpace(path))throw new FormatException("--path 需要具体的游戏目录或 EXE。");
        if(mode!=null && mode!="copy" && mode!="compress" && (mode!="preview" || spec.Action=="library_add"))
            throw new FormatException("处理模式无效。用法：dctool "+spec.Name+" "+spec.Usage);
        int index=0;
        if(options.TryGetValue("--offset",out offset) &&
           (!Int32.TryParse(offset,NumberStyles.None,CultureInfo.InvariantCulture,out index) || index<0))
            throw new FormatException("--offset 需要从 0 开始的整数。");
        command.offset=index;
        if(options.TryGetValue("--ids",out ids)) {
            if(path!=null)throw new FormatException("--path 与 --ids 请只提供一个。");
            var values=ids.Split(',');
            if(values.Length>40)throw new FormatException("每次最多指定 40 个 ID。");
            command.ids=values.Select(value=>{
                int id;
                if(!Int32.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out id) || id<=0)
                    throw new FormatException("--ids 需要用逗号分隔的正整数，例如 1,2。");
                return id;
            }).Distinct().ToArray();
        }
        return command;
    }

    static bool Matches(Command command,List<string> words) {
        string[] name=command.Name.Split(' ');
        return words.Count>name.Length && name.SequenceEqual(words.Skip(1).Take(name.Length));
    }

    static List<string> Split(string line) {
        if(String.IsNullOrWhiteSpace(line) || line.Length>4096 || line.Any(Char.IsControl))
            throw new FormatException("请输入一条不超过 4096 字符的命令。");
        var words=new List<string>();
        for(int index=0;index<line.Length;) {
            if(Char.IsWhiteSpace(line[index])) {index++;continue;}
            char quote=line[index];
            if(quote=='"' || quote=='\'') {
                int end=line.IndexOf(quote,index+1);
                if(end<0 || end+1<line.Length && !Char.IsWhiteSpace(line[end+1]))
                    throw new FormatException("请用成对引号包住参数，并以空格分隔。");
                words.Add(line.Substring(index+1,end-index-1));index=end+1;
            } else {
                int end=index;
                while(end<line.Length && !Char.IsWhiteSpace(line[end])) {
                    if(line[end]=='"' || "|;&<>`".IndexOf(line[end])>=0)throw new FormatException("请用引号包住特殊字符，只提交一条 DCTool 命令。");
                    end++;
                }
                words.Add(line.Substring(index,end-index));index=end;
            }
        }
        return words;
    }
}
