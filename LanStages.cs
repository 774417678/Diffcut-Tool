using System;
using System.Collections.Generic;
using System.Net.Security;
using System.Threading;
internal sealed partial class LanHost {
    // An admission is always in exactly one FIFO. Move under gate, never do I/O under it.
    readonly List<string>[] stages={new List<string>(),new List<string>(),new List<string>()};
    bool exclusive;
    bool Admit(string id,bool pipeline){
        lock(gate){
            if(stopping || exclusive || (!pipeline && active!=0) || stages[0].Count!=0 || active>=4)return false;
            stages[0].Add(id);active++;exclusive=!pipeline;return true;
        }
    }
    void Advance(string id,int stage,Lane lane,SslStream socket){
        lock(gate){
            if(stages[stage-1][0]!=id)throw new InvalidOperationException();
            stages[stage-1].RemoveAt(0);stages[stage].Add(id);
            if(stage==1)pendingLane=null;
            meter.ClearStage(stage-1);Monitor.PulseAll(gate);
        }
        for(;;){
            Control(lane,socket,"WORK");
            lock(gate){if(stages[stage][0]==id)return;Monitor.Wait(gate,2500);}
        }
    }
    void Depart(string id){
        lock(gate){
            for(int i=0;i<stages.Length;i++){
                if(stages[i].Count!=0 && stages[i][0]==id){meter.ClearStage(i);if(i==0)pendingLane=null;}
                stages[i].Remove(id);
            }
            active--;if(active==0)exclusive=false;Monitor.PulseAll(gate);
        }
    }
    string Summary(){lock(gate){return active==0?state:String.Format("接收 {0}   ·   裁剪 {1}   ·   回传 {2}",stages[0].Count,Math.Min(1,stages[1].Count),Math.Min(1,stages[2].Count))+((stages[1].Count+stages[2].Count>Math.Min(1,stages[1].Count)+Math.Min(1,stages[2].Count))?"   ·   有排队":"");}}
}
