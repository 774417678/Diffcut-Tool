using System; using System.IO; using System.Linq; using System.Collections.Generic; using System.Web.Script.Serialization;
// Compile with the launcher sources and /main:WindowsDefaultsTests in an isolated directory.
class WindowsDefaultsTests {
 static void Main(string[] args) {
 var json=new JavaScriptSerializer();
 var path=Path.Combine(Library.Base,"diffcut-paths.json");
 if(File.Exists(path))throw new Exception("Test requires a clean folder");
 var current=StoragePaths.Load();
 var baseline=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(args.Single()));
 int checkedValues=0;
 foreach(var pair in baseline) {
 if(pair.Key=="game"||pair.Key=="runtime")continue;
 var field=typeof(StoragePaths).GetProperty(pair.Key);
 if(field==null||!Equals(pair.Value,field.GetValue(current,null)))throw new Exception("Default mismatch: "+pair.Key);
 checkedValues++;
 }
 if(current.game!="game"||current.runtime!="runtime")throw new Exception("Nonportable paths");
 try {
 File.WriteAllText(path,"{\"theme\":\"system\",\"deltaDirect\":false,\"workers\":3,\"threads\":6,\"audioQuality\":160}");
 var old=StoragePaths.Load();
 if(old.theme!="system"||old.deltaDirect||old.workers!=3||old.threads!=6||old.audioCodec!="opus"||old.opusRate!=160)throw new Exception("Saved override or legacy migration regressed");
 } finally {File.Delete(path);}
 Console.WriteLine("PASS: "+checkedValues+" settings match the release profile; paths portable and overrides preserved.");
 }
}