using System;
using System.IO;
using System.Linq;
using System.Text;

internal static class LoaderMaintenanceTests {
    static void Check(bool ok,string why) { if(!ok)throw new Exception(why); }
    public static void Main(string[] args) {
        var root=Path.Combine(Path.GetTempPath(),"dt-loader-test-"+Guid.NewGuid().ToString("N"));
        var bundled=DeltaLoaderMaintenance.Bundled(args[0]);
        try {
            Directory.CreateDirectory(root);
            var modified=Path.Combine(root,"modified.js");
            File.WriteAllText(modified,File.ReadAllText(args[0])+"\n// unknown change");
            try {DeltaLoaderMaintenance.Bundled(modified);throw new Exception("accepted an unknown update source");}
            catch(IOException) {}
            if(args.Length==1) {
                Console.WriteLine("Bundled loader accepted, modified update source rejected");
                return;
            }
            foreach(var mv in new[]{true,false}) {
                var dir=Path.Combine(root,mv?"MV":"MZ");var web=mv?Path.Combine(dir,"www"):dir;var js=Path.Combine(web,"js");
                Directory.CreateDirectory(Path.Combine(js,"cgt-png"));
                var exe=Path.Combine(dir,mv?Game.Marker:"Game.exe");File.WriteAllText(exe,"");
                File.WriteAllText(Path.Combine(js,mv?"rpg_core.js":"rmmz_core.js"),"");
                File.WriteAllText(Path.Combine(js,"cgt-png/png.js"),"png-probe");
                File.WriteAllText(Path.Combine(js,"cgt-index.json"),"{\"version\":2,\"files\":[]}");
                File.WriteAllText(Path.Combine(web,"index.html"),"<script src=\"js/cgt-delta.js\"></script>");
                File.WriteAllText(Path.Combine(dir,"save.dat"),"keep");
                var loader=Path.Combine(js,"cgt-delta.js");
                File.WriteAllText(loader,File.ReadAllText(args[1]).Replace("\r\n","\n").Replace("\n","\r\n"),new UTF8Encoding(true));
                var original=File.ReadAllBytes(loader);var game=Game.Read(exe);var candidate=DeltaLoaderMaintenance.Inspect(root,game);
                Check(candidate!=null,"official loader detected");
                File.AppendAllText(loader,"// custom change");
                Check(DeltaLoaderMaintenance.Inspect(root,game)==null,"custom loader skipped");
                try {DeltaLoaderMaintenance.Replace(root,candidate,bundled);throw new Exception("overwrote changed file");} catch(IOException){}
                File.WriteAllBytes(loader,original);
                var backup=DeltaLoaderMaintenance.Replace(root,candidate,bundled);
                Check(File.ReadAllBytes(loader).SequenceEqual(bundled) && File.ReadAllBytes(backup).SequenceEqual(original),"replacement and exact backup");
                Check(DeltaLoaderMaintenance.Inspect(root,game)==null,"current loader skipped");
                Check(File.ReadAllText(Path.Combine(dir,"save.dat"))=="keep" && File.ReadAllText(Path.Combine(js,"cgt-png/png.js"))=="png-probe","other files unchanged");
                File.WriteAllBytes(loader,original);File.WriteAllText(Path.Combine(dir,".diffcut-loader"),"");
                Check(DeltaLoaderMaintenance.Inspect(root,Game.Read(exe))==null,"external loader skipped");
            }
            Console.WriteLine("MV shared / MZ standalone detection, backup, mutation and external skip passed");
        } finally {Directory.Delete(root,true);}
    }
}
