using System;
using System.IO;
using System.Net.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
internal sealed partial class LanHost {
    void JoinStream(SslStream s,string ticket,string token){Lane l;lock(gate){l=pendingLane;if(l==null||l.peer==null||l.frozen||l.ticket!=ticket||l.peer!=Hash(Utf.GetBytes(token))||l.extra.Count>=3)return;Say(s,"JOINED");l.extra.Add(s);}l.done.Wait();}
    sealed class Part{internal int id,count,source;internal byte[] data=new byte[256*1024];}
    static void Exact(Stream s,byte[] buf,int n){int at=0;while(at<n){int r=s.Read(buf,at,n-at);if(r<=0)throw new EndOfStreamException("分片不完整");at+=r;}}
    string BondTransfer(Stream from,Stream to,long size,Lane lane,bool rx){
        var streams=(new Stream[]{rx?from:to}).Concat(lane.extra).ToArray();const int B=256*1024;int count=(int)((size+B-1)/B),k=streams.Length,stage=rx?1:7;long n=0,last=0,at=0;var clock=Stopwatch.StartNew();meter.Publish(stage,0,size);
        using(var h=new SHA256Cng())using(var stop=new CancellationTokenSource())using(var q=new BlockingCollection<Part>())using(var free=new BlockingCollection<Part>()){
            var credit=Enumerable.Range(0,k).Select(i=>new BlockingCollection<Part>()).ToArray();if(rx)for(int i=0;i<k;i++)for(int j=0;j<14;j++)credit[i].Add(new Part{source=i});else for(int j=0;j<12;j++)free.Add(new Part());var t=stop.Token;
            var workers=streams.Select((s,i)=>Task.Factory.StartNew(()=>{try{if(rx){var id=new byte[4];int prev=-1;for(;;){Exact(s,id,4);int ix=BitConverter.ToInt32(id,0);if(ix==-1){q.Add(new Part{id=-1,source=i},t);return;}if(ix<=prev||ix>=count)throw new InvalidDataException("分片序号错误");var p=credit[i].Take(t);p.id=prev=ix;p.count=(int)Math.Min(B,size-(long)ix*B);Exact(s,p.data,p.count);q.Add(p,t);}}foreach(var p in q.GetConsumingEnumerable(t)){s.Write(BitConverter.GetBytes(p.id),0,4);s.Write(p.data,0,p.count);free.Add(p,t);}s.Write(BitConverter.GetBytes(-1),0,4);s.Flush();}catch{stop.Cancel();throw;}},t,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray();
            try{int done=0,index=0;var pending=new Dictionary<int,Part>();while(index<count||(rx&&done<k)){Part p;if(rx){if(!pending.TryGetValue(index,out p)){if(done==k)throw new InvalidDataException("缺少分片");var b=q.Take(t);if(b.id==-1){done++;continue;}if(b.id<index||pending.ContainsKey(b.id))throw new InvalidDataException("重复分片");pending.Add(b.id,b);continue;}pending.Remove(index);to.Write(p.data,0,p.count);}else{p=free.Take(t);p.id=index;p.count=(int)Math.Min(B,size-n);Exact(from,p.data,p.count);}h.TransformBlock(p.data,0,p.count,null,0);n+=p.count;index++;if(rx)credit[p.source].Add(p,t);else q.Add(p,t);long ms=clock.ElapsedMilliseconds;if(ms-last>=500){meter.Publish(stage,n,size,(n-at)*1000/(ms-last));last=ms;at=n;}}if(!rx)q.CompleteAdding();Task.WaitAll(workers);if(n!=size)throw new IOException("聚合传输长度错误");h.TransformFinalBlock(new byte[0],0,0);to.Flush();return Hex(h.Hash);}catch{stop.Cancel();foreach(var s in streams)try{s.Close();}catch{}try{Task.WaitAll(workers);}catch{}throw;}finally{foreach(var c in credit)c.Dispose();}}
    }
}
