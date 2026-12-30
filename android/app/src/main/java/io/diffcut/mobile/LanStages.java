package io.diffcut.mobile;
import java.util.*;

/** The owner thread adds jobs in FIFO order. A later job cannot overtake a slow predecessor. */
final class LanStages {
    static final int UPLOAD=0, WORK=1, DOWNLOAD=2, EXTRACT=3, LIMIT=4;
    private final LinkedHashMap<String,Integer> stage=new LinkedHashMap<>();
    synchronized boolean addDownload(String id){
        if(stage.size()>=LIMIT || stage.containsKey(id))return false;
        if(stage.containsValue(-1))return false;
        stage.put(id,-1);return true;
    }
    synchronized boolean add(String id){
        if(stage.size()>=LIMIT || stage.containsKey(id) || stage.containsValue(UPLOAD))return false;
        stage.put(id,UPLOAD);return true;
    }
    synchronized boolean enter(String id,int target,long timeout)throws InterruptedException{
        Integer old=stage.get(id);
        if(old==null || target<=old)throw new IllegalStateException("无效的任务阶段");
        if((target==EXTRACT && stage.containsValue(EXTRACT)) || (target==DOWNLOAD && stage.containsValue(DOWNLOAD))){wait(timeout);return false;}
        for(Map.Entry<String,Integer> e:stage.entrySet()){
            if(id.equals(e.getKey()))break;
            if(e.getValue()<=target && target!=WORK && !(target==DOWNLOAD && old==-1) && !(target==EXTRACT && e.getValue()<DOWNLOAD)){wait(timeout);return false;}
        }
        stage.put(id,target);notifyAll();return true;
    }
    synchronized void finish(String id){stage.remove(id);notifyAll();}
}
