using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

internal sealed partial class LanHost {
    static void Control(Lane lane,Stream primary,string value){
        if(lane!=null&&lane.reliable!=null)lane.reliable.Broadcast(value);
        else Say(primary,value);
    }
    // CUT4: one owner per TLS stream. Acknowledgements cover a batch on that stream only.
    sealed class ReliableBond {
        const int B=256*1024, Window=32, Batch=4;
        readonly LanHost host;
        readonly SslStream[] streams;
        readonly bool[] live;
        internal ReliableBond(LanHost owner,SslStream primary,List<SslStream> extra){
            host=owner;streams=new[]{primary}.Concat(extra).ToArray();
            live=Enumerable.Repeat(true,streams.Length).ToArray();
        }
        static bool NetworkError(Exception e){return e is IOException || e is ObjectDisposedException || e is System.Net.Sockets.SocketException;}
        void Retire(int j){live[j]=false;try{streams[j].Close();}catch{}}
        void Check(){if(!live.Any(x=>x))throw new IOException("聚合线路全部断开");}
        internal void Broadcast(string message){
            for(int j=0;j<live.Length;j++)if(live[j])try{Say(streams[j],message);}catch(Exception e){if(!NetworkError(e))throw;Retire(j);}
            Check();
        }
        internal string ReadControl(){
            string common=null;
            for(int j=0;j<live.Length;j++)if(live[j]){
                string message;
                try{message=Line(streams[j]);}catch(Exception e){if(!NetworkError(e))throw;Retire(j);continue;}
                if(common!=null&&common!=message)throw new InvalidDataException("控制消息不一致");
                common=message;
            }
            Check();return common;
        }
        static int ReadInt(Stream s){byte[] buf=new byte[4];Exact(s,buf,4);return IPAddress.NetworkToHostOrder(BitConverter.ToInt32(buf,0));}
        static void WriteInt(Stream s,int value){s.Write(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(value)),0,4);}
        sealed class Chunk {internal readonly byte[] data=new byte[B];internal int id,n;internal bool uncertain;}
        sealed class Phase {
            readonly ReliableBond owner;
            readonly Stream file;
            readonly long size;
            readonly int count,stage;
            readonly SHA256 hash;
            readonly Queue<Chunk> free=new Queue<Chunk>(),ready=new Queue<Chunk>();
            readonly Dictionary<int,Chunk> pending=new Dictionary<int,Chunk>();
            readonly bool[] ack;
            readonly Stopwatch clock=Stopwatch.StartNew();
            int first,active;long n,last,at;Exception failed;
            internal Phase(ReliableBond bond,Stream file,long size,bool rx,SHA256 hash){
                this.owner=bond;this.file=file;this.size=size;this.hash=hash;
                stage=rx?1:7;count=(int)((size+B-1)/B);ack=new bool[count];
                for(int i=0;i<Window+owner.live.Length;i++)free.Enqueue(new Chunk());
            }
            void Trace(string kind,int lane,int id){
#if BOND_QA
                Audit(kind,lane,id);
#endif
            }
            void Move(Chunk b){
                hash.TransformBlock(b.data,0,b.n,null,0);n+=b.n;
                long ms=clock.ElapsedMilliseconds;
                if(ms-last>=500){owner.host.meter.Publish(stage,n,size,(n-at)*1000/(ms-last));last=ms;at=n;}
            }
            void Payload(Stream s,int lane,Chunk b,bool rx){
#if BOND_QA
                if(Inject(owner.streams,lane,b.id,rx,s,b.data,b.n))throw new EndOfStreamException("QA disconnect");
#endif
                if(rx)Exact(s,b.data,b.n);else s.Write(b.data,0,b.n);
            }
            void Receive(int j){
                var s=owner.streams[j];int tail=-1;
                for(;;){
                    Chunk b;
                    try{
                        int id=ReadInt(s);if(id==-1)return;
                        if(id==-2){if(tail<0)throw new InvalidDataException("空确认");WriteInt(s,tail);s.Flush();tail=-1;continue;}
                        if(id<0){
                            int ix=-3-id;if(ix<0||ix>=count)throw new InvalidDataException("无效查询");
                            bool present;lock(this)present=ix<first||pending.ContainsKey(ix);
                            WriteInt(s,present?1:0);s.Flush();continue;
                        }
                        if(id>=count)throw new InvalidDataException("分片越界");
                        lock(this)b=free.Dequeue();
                        b.id=tail=id;b.n=(int)Math.Min(B,size-(long)id*B);Payload(s,j,b,true);
                    }catch(Exception e){if(!NetworkError(e))throw;owner.Retire(j);return;}
                    lock(this){
                        Trace("recv",j,b.id);
                        if(b.id>=first+Window)throw new InvalidDataException("超出接收窗口");
                        if(b.id<first||pending.ContainsKey(b.id)){free.Enqueue(b);continue;}
                        pending.Add(b.id,b);
                        while(pending.TryGetValue(first,out b)){
                            pending.Remove(first);file.Write(b.data,0,b.n);Move(b);Trace("commit",j,first++);free.Enqueue(b);
                        }
                    }
                }
            }
            void Wait(){
                if(failed!=null)throw new IOException("聚合任务中止",failed);
                if(active==0)throw new IOException("无可用线路");
                Monitor.Wait(this,500);
            }
            void Confirm(int j,Chunk b){
                lock(this){
                    if(ack[b.id])throw new InvalidDataException("重复确认");
                    ack[b.id]=true;Trace("ack",j,b.id);free.Enqueue(b);
                    while(first<count&&ack[first])first++;
                    Monitor.PulseAll(this);
                }
            }
            void Send(int j){
                var s=owner.streams[j];
                // Pipeline bounded batches. Drain prior ACKs before a recovery query.
                var flight=new Queue<List<Chunk>>();
                for(;;){
                    try{
                        while(flight.Count<3){
                            var batch=new List<Chunk>();
                            lock(this){
                                while(ready.Count==0&&first<count&&flight.Count==0)Wait();
                                while(ready.Count>0&&batch.Count<Batch){
                                    if(flight.Count!=0&&ready.Peek().uncertain)break;
                                    batch.Add(ready.Dequeue());
                                }
                            }
                            if(batch.Count==0){if(flight.Count!=0)break;WriteInt(s,-1);s.Flush();return;}
                            flight.Enqueue(batch);
                            for(int k=batch.Count-1;k>=0;k--){
                                var b=batch[k];if(!b.uncertain)continue;
                                WriteInt(s,-3-b.id);s.Flush();int have=ReadInt(s);
                                if(have==1){batch.RemoveAt(k);Confirm(j,b);}
                                else if(have!=0)throw new InvalidDataException("无效查询应答");
                            }
                            if(batch.Count==0){flight.Dequeue();continue;}
                            foreach(var b in batch){Trace("send",j,b.id);WriteInt(s,b.id);Payload(s,j,b,false);}
                            WriteInt(s,-2);s.Flush();
                        }
                        var head=flight.Peek();
                        if(ReadInt(s)!=head[head.Count-1].id)throw new InvalidDataException("确认不匹配");
                        flight.Dequeue();foreach(var b in head)Confirm(j,b);
                    }catch(Exception e){
                        if(!NetworkError(e))throw;
                        lock(this){foreach(var group in flight)foreach(var b in group){b.uncertain=true;ready.Enqueue(b);}Monitor.PulseAll(this);}
                        owner.Retire(j);return;
                    }
                }
            }
            void Produce(){
                for(int id=0;id<count;id++){
                    Chunk b;lock(this){while(id>=first+Window)Wait();if(failed!=null)throw failed;b=free.Dequeue();}
                    b.id=id;b.n=(int)Math.Min(B,size-n);b.uncertain=false;Exact(file,b.data,b.n);Move(b);
                    lock(this){ready.Enqueue(b);Monitor.PulseAll(this);}
                }
            }
            void Abort(Exception e){
                lock(this){if(failed!=null)return;failed=e;Monitor.PulseAll(this);}
                foreach(var s in owner.streams)try{s.Close();}catch{}
            }
            internal string Run(bool rx){
                owner.host.meter.Publish(stage,0,size);
                var lanes=Enumerable.Range(0,owner.live.Length).Where(i=>owner.live[i]).ToArray();active=lanes.Length;
                var workers=lanes.Select(j=>Task.Factory.StartNew(()=>{
                    try{if(rx)Receive(j);else Send(j);}catch(Exception e){Abort(e);}
                    finally{lock(this){active--;Monitor.PulseAll(this);}}
                },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray();
                try{if(!rx)Produce();}catch(Exception e){Abort(e);}
                Task.WaitAll(workers);if(failed!=null)throw failed;owner.Check();
                if(n!=size||first!=count)throw new IOException("聚合分片不完整");
                if(rx)file.Flush();hash.TransformFinalBlock(new byte[0],0,0);
                return Hex(hash.Hash);
            }
        }
        internal string Transfer(Stream file,long size,bool rx){
            using(var hash=new SHA256Cng())return new Phase(this,file,size,rx,hash).Run(rx);
        }
    }
}
