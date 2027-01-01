using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;

public sealed class CompressionProfile {
    public string id {get;set;}
    public string name {get;set;}
    public string description {get;set;}
    public Dictionary<string,object> values {get;set;}
    static readonly PropertyInfo[] Fields=("rpgDiffcut share imageFormat imageReencode webpMethod webpQuality audioEnabled audioCodec audioQuality videoEnabled videoCodec av1Preset av1Crf unity unityDiff withBundles godotDiffcut godotWebpEnabled godotWebpMethod godotWebpQuality godotDelta godotLossy godotLossyQuality godotAudioEnabled godotCustomRate godotOpusRate godotExtraMP3 godotVideo godotLastVideo godotCustomPreset godotAv1Preset godotCustomCrf godotAv1Crf kiriDelta kiriPimg kiriHigh kiriLevel kiriAudioEnabled kiriVideoEnabled ntfs lzx level deltaMode opusRate hevcPreset hevcCrf quality godotSkipProject godotCustomQuality godotTheoraQuality").Split(' ').Select(k=>typeof(StoragePaths).GetProperty(k)).ToArray();
    internal void Capture(StoragePaths s){
        s.Normalize(); values=Fields.ToDictionary(f=>f.Name,f=>f.GetValue(s,null));
    }
    internal void Apply(StoragePaths s){
        foreach(var f in Fields){object v;if(values!=null && values.TryGetValue(f.Name,out v) && v!=null && v.GetType()==f.PropertyType)f.SetValue(s,v,null);}
        s.Normalize();
    }
    internal StoragePaths Read(){var s=new StoragePaths();Apply(s);return s;}
    internal bool Matches(StoragePaths s){return Fields.All(f=>Object.Equals(values[f.Name],f.GetValue(s,null)));}
}

public sealed class CompressionProfiles {
    public List<CompressionProfile> entries {get;set;}
    public string active {get;set;}
    public CompressionProfile lan {get;set;}
    internal static readonly string[] Keys={"none","low","medium","high","xhigh","max","ultra"};
    static readonly string[] Captions={"保留手动设置","无损图片，保留影音","无损图片，压缩部分视频","增加差分和配音压缩","LZMA 与音频压缩","有损图片与 AV1 视频","体积优先，画质降低"};
    internal CompressionProfile Current {get{return entries.First(x=>x.id==active);}}
    internal CompressionProfiles Copy(){var j=new JavaScriptSerializer();return j.Deserialize<CompressionProfiles>(j.Serialize(this));}
    internal static CompressionProfile Default(string id,StoragePaths manual){
        int i=Array.IndexOf(Keys,id);bool network=id=="lan";
        var p=new CompressionProfile{id=id,name=network?"局域网裁剪":id,description=network?"独立处理手机发来的游戏":Captions[i]};
        p.Capture(i==0?manual:Factory(network?"medium":id));return p;
    }
    internal static CompressionProfiles Open(StoragePaths s){
        var b=s.profiles??new CompressionProfiles();var old=b.entries??new List<CompressionProfile>();
        b.entries=new List<CompressionProfile>();
        foreach(string key in Keys.Concat(new[]{"lan"})){
            var p=Default(key,s);var saved=key=="lan"?b.lan:old.FirstOrDefault(x=>x!=null && x.id==key);
            if(saved!=null){var data=p.Read();saved.Apply(data);p.Capture(data);if(!String.IsNullOrWhiteSpace(saved.description))p.description=saved.description;}
            if(key=="lan")b.lan=p;else b.entries.Add(p);
        }
        foreach(var p in old){Guid g;if(p==null || !Guid.TryParseExact(p.id,"N",out g) || String.IsNullOrWhiteSpace(p.name) || b.entries.Any(x=>x.id==p.id))continue;
            p.Capture(p.Read());if(String.IsNullOrWhiteSpace(p.description))p.description="使用自定义压缩参数";b.entries.Add(p);}
        if(!b.entries.Any(x=>x.id==b.active) || !b.Current.Matches(s))b.active="none";
        if(b.active=="none")b.Current.Capture(s);s.profiles=b;return b;
    }
    internal void Track(StoragePaths s){
        if(Current.Matches(s))return;
        active="none";
        Current.Capture(s);
    }
    internal void Select(string id,StoragePaths s){
        var p=entries.First(x=>x.id==id);active=p.id;p.Apply(s);
    }
    internal CompressionProfile Add(string name,string description,StoragePaths s){
        var p=new CompressionProfile{id=Guid.NewGuid().ToString("N"),name=name,description=description};p.Capture(s);entries.Add(p);return p;
    }
    // The workbook's parameter sheet takes precedence over the summary. Thread counts and library settings remain global.
    static StoragePaths Factory(string key){
        switch(key){
            case "low": return new StoragePaths {
                rpgDiffcut=true, share=true, imageFormat="auto", imageReencode=false, webpMethod=6, webpQuality=92,
                audioEnabled=false, audioCodec="vorbis", audioQuality=7, videoEnabled=false, videoCodec="av1", av1Preset=8, av1Crf=35,
                unity=0, unityDiff=false, withBundles=true,
                godotDiffcut=true, godotWebpEnabled=true, godotWebpMethod=6, godotWebpQuality=92, godotDelta=false, godotLossy=false,
                godotAudioEnabled=false, godotCustomRate=true, godotOpusRate=32, godotExtraMP3=false,
                godotVideo="keep", godotLastVideo="av1", godotCustomPreset=true, godotAv1Preset=8, godotCustomCrf=true, godotAv1Crf=35,
                kiriDelta=true, kiriPimg=true, kiriHigh=false, kiriLevel=9, kiriAudioEnabled=false, kiriVideoEnabled=false,
                ntfs="off", lzx=false };
            case "medium": return new StoragePaths {
                rpgDiffcut=true, share=true, imageFormat="auto", imageReencode=false, webpMethod=6, webpQuality=92,
                audioEnabled=false, audioCodec="vorbis", audioQuality=7, videoEnabled=false, videoCodec="av1", av1Preset=8, av1Crf=35,
                unity=0, unityDiff=false, withBundles=true,
                godotDiffcut=true, godotWebpEnabled=true, godotWebpMethod=6, godotWebpQuality=92, godotDelta=false, godotLossy=false,
                godotAudioEnabled=false, godotCustomRate=true, godotOpusRate=32, godotExtraMP3=false,
                godotVideo="av1", godotLastVideo="av1", godotCustomPreset=true, godotAv1Preset=8, godotCustomCrf=true, godotAv1Crf=35,
                kiriDelta=true, kiriPimg=true, kiriHigh=false, kiriLevel=9, kiriAudioEnabled=false, kiriVideoEnabled=true,
                ntfs="off", lzx=true };
            case "high": return new StoragePaths {
                rpgDiffcut=true, share=true, imageFormat="auto", imageReencode=false, webpMethod=6, webpQuality=92,
                audioEnabled=false, audioCodec="vorbis", audioQuality=7, videoEnabled=false, videoCodec="av1", av1Preset=8, av1Crf=35,
                unity=0, unityDiff=true, withBundles=true,
                godotDiffcut=true, godotWebpEnabled=true, godotWebpMethod=6, godotWebpQuality=92, godotDelta=false, godotLossy=false,
                godotAudioEnabled=true, godotCustomRate=true, godotOpusRate=48, godotExtraMP3=false,
                godotVideo="av1", godotLastVideo="av1", godotCustomPreset=true, godotAv1Preset=8, godotCustomCrf=true, godotAv1Crf=35,
                kiriDelta=true, kiriPimg=true, kiriHigh=true, kiriLevel=4, kiriAudioEnabled=false, kiriVideoEnabled=true,
                ntfs="off", lzx=true };
            case "xhigh": return new StoragePaths {
                rpgDiffcut=true, share=true, imageFormat="auto", imageReencode=false, webpMethod=6, webpQuality=92,
                audioEnabled=true, audioCodec="vorbis", audioQuality=7, videoEnabled=false, videoCodec="av1", av1Preset=8, av1Crf=35,
                unity=1, unityDiff=true, withBundles=true,
                godotDiffcut=true, godotWebpEnabled=true, godotWebpMethod=6, godotWebpQuality=92, godotDelta=false, godotLossy=false,
                godotAudioEnabled=true, godotCustomRate=true, godotOpusRate=48, godotExtraMP3=false,
                godotVideo="av1", godotLastVideo="av1", godotCustomPreset=true, godotAv1Preset=8, godotCustomCrf=true, godotAv1Crf=35,
                kiriDelta=true, kiriPimg=true, kiriHigh=true, kiriLevel=5, kiriAudioEnabled=false, kiriVideoEnabled=true,
                ntfs="off", lzx=true };
            case "max": return new StoragePaths {
                rpgDiffcut=true, share=true, imageFormat="webp-lossy", imageReencode=false, webpMethod=6, webpQuality=92,
                audioEnabled=true, audioCodec="vorbis", audioQuality=7, videoEnabled=true, videoCodec="av1", av1Preset=8, av1Crf=35,
                unity=1, unityDiff=true, withBundles=true,
                godotDiffcut=true, godotWebpEnabled=true, godotWebpMethod=6, godotWebpQuality=92, godotDelta=true, godotLossy=false,
                godotAudioEnabled=true, godotCustomRate=true, godotOpusRate=48, godotExtraMP3=false,
                godotVideo="av1", godotLastVideo="av1", godotCustomPreset=true, godotAv1Preset=8, godotCustomCrf=true, godotAv1Crf=35,
                kiriDelta=true, kiriPimg=true, kiriHigh=true, kiriLevel=5, kiriAudioEnabled=false, kiriVideoEnabled=true,
                ntfs="off", lzx=true };
            case "ultra": return new StoragePaths {
                rpgDiffcut=true, share=true, imageFormat="webp-lossy", imageReencode=false, webpMethod=6, webpQuality=88,
                audioEnabled=true, audioCodec="vorbis", audioQuality=6, videoEnabled=true, videoCodec="av1", av1Preset=8, av1Crf=40,
                unity=1, unityDiff=true, withBundles=true,
                godotDiffcut=true, godotWebpEnabled=true, godotWebpMethod=6, godotWebpQuality=92, godotDelta=true, godotLossy=true,
                godotAudioEnabled=true, godotCustomRate=true, godotOpusRate=32, godotExtraMP3=false,
                godotVideo="av1", godotLastVideo="av1", godotCustomPreset=true, godotAv1Preset=8, godotCustomCrf=true, godotAv1Crf=40,
                kiriDelta=true, kiriPimg=true, kiriHigh=true, kiriLevel=6, kiriAudioEnabled=true, kiriVideoEnabled=true,
                ntfs="off", lzx=true };
            default:throw new ArgumentException("未知压缩预设");
        }
    }
    internal static void SnapshotLan(string folder){
        var global=StoragePaths.Load();var s=global.profiles.lan.Read().WorkerSettings();
        var args=new {diffcut=s.rpgDiffcut,level=s.level,workers=Math.Min(8,global.workers),webp=s.webp,webp_method=s.webpMethod,webp_quality=s.webpQuality,
            image_format=s.imageFormat,image_reencode=s.imageReencode,delta_mode=s.deltaMode,audio=s.audioEnabled?s.AudioProfile:0,
            video=s.videoEnabled?s.videoCodec:null,video_preset=s.videoEnabled?s.VideoPreset:null,video_crf=s.videoEnabled?(int?)s.VideoCrf:null};
        string file=Path.Combine(folder,"compression.json");File.WriteAllText(file+".tmp",new JavaScriptSerializer().Serialize(args));File.Move(file+".tmp",file);
    }
}
