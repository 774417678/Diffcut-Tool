using System;
using System.IO;
using System.Threading;

internal static class CompressionRatioTests {
    static void Check(bool value,string message) { if(!value)throw new Exception(message); }
    static void Main() {
        var root=Path.Combine(Path.GetTempPath(),"dctool-ratio-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            Check(Game.Read(Path.Combine(root,"Game.exe")).Ratio==null,"old game has no record");
            File.WriteAllBytes(Path.Combine(root,"Game.exe"),new byte[100]);
            var profile=Directory.CreateDirectory(Path.Combine(root,".delta-user"));
            File.WriteAllBytes(Path.Combine(profile.FullName,"ignore"),new byte[100]);
            Check(CompressionRatio.TryMeasure(root,CancellationToken.None)==100,"logical bytes exclude profile");
            CompressionRatio.Save(root,200,100);
            Check(Game.Read(Path.Combine(root,"Game.exe")).Ratio==50,"game reads ratio");
            Check(CompressionRatio.TryMeasure(root,CancellationToken.None)==100,"measurement excludes receipt");
            const long mb=1024L*1024;
            Check(CompressionRatio.Format(1)=="<0.01 MB","tiny files");
            Check(CompressionRatio.Format(1023*mb)=="1023 MB","megabytes");
            Check(CompressionRatio.Format(1024*mb)=="1 GB","binary gigabyte boundary");
            Check(CompressionRatio.Describe(4096*mb,mb/2)=="4 GB → 0.5 MB","mixed units");
            Check(CompressionRatio.Tint(25)==CompressionRatio.Tint(50),"green below 50");
            Check(CompressionRatio.Tint(75).G>CompressionRatio.Tint(100).G,"yellow versus red");
            Check(CompressionRatio.Tint(60)!=CompressionRatio.Tint(70),"intermediate color changes");
            File.WriteAllText(Path.Combine(root,".diffcut-size.txt"),"0 100");
            Check(Game.Read(Path.Combine(root,"Game.exe")).Ratio==null,"invalid record ignored");
        } finally {Directory.Delete(root,true);}
        Console.WriteLine("Compression ratio receipt, fallback and colors passed");
    }
}
