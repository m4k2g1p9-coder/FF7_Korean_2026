using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Collections.Generic;
using System.Diagnostics;
namespace IndependentFF7Patch {
internal static class InstallerFixtureTests {
 const string Prefix=@"ff7\workingdir\data\layout_pc\system\jp\";
 static readonly string[] Names={"Sys_0125.png","Sys_0126.png","Reward_3x_title.png","Reward_3x_help.png","Speed_2x_title.png","Speed_2x_help.png"};
 static readonly List<string> Passed=new List<string>();
 sealed class Fx { internal string Root,Game,Id; internal Package Package; internal Engine Engine(Action<string> log=null){return new Engine(Package,Game,log??delegate{});} }
 static void Assert(bool ok,string why){if(!ok)throw new Exception(why);}
 static void Reject(Action act,string why){bool rejected=false;try{act();}catch(InvalidOperationException){rejected=true;}catch(IOException){rejected=true;}Assert(rejected,"Expected refusal: "+why);}
 static byte[] Bytes(string s){return Encoding.UTF8.GetBytes(s);}
 static void Write(string p,byte[] bytes){Directory.CreateDirectory(Path.GetDirectoryName(p));File.WriteAllBytes(p,bytes);}
 static string Target(int i,string id){return id+"-target-"+i;}
 static string At(Fx f,int i){return Path.Combine(f.Game,Prefix+Names[i]);}
 static BuildProfile Profile(string id,string native,string manifest){return (BuildProfile)Activator.CreateInstance(typeof(BuildProfile),BindingFlags.NonPublic|BindingFlags.Instance,null,new object[]{id,id,native,manifest,new string('0',64),new string('1',64)},null);}
 static byte[] Native(){var b=new byte[512];b[0]=0x4d;b[1]=0x5a;b[0x3c]=0x80;b[0x80]=0x50;b[0x81]=0x45;b[0x84]=0x64;b[0x85]=0x86;b[0x98]=0x0b;b[0x99]=0x02;return b;}
 static Fx Make(string root,string id,bool extended,string sharedGame=null) {
  var f=new Fx{Root=root,Game=sharedGame??Path.Combine(root,"g"),Id=id};
  Directory.CreateDirectory(root);Directory.CreateDirectory(f.Game);
  var native=Native();if(!File.Exists(Path.Combine(f.Game,"FFVII.exe")))Write(Path.Combine(f.Game,"FFVII.exe"),native);
  var m=new Manifest{format=1,native_exe_sha256=Program.BytesHash(native),files=new List<ManifestFile>(),support_files=new List<ManifestFile>()};
  for(int i=0;i<(extended?Names.Length:2);i++) {
   var data=Bytes(Target(i,id));var entry=new ManifestFile{path=Prefix+Names[i],source_absent=i>=2,source_sha256=i>=2?null:Program.BytesHash(Bytes("original-"+i)),target_sha256=Program.BytesHash(data),target_size=data.Length};
   m.files.Add(entry);
   Write(Path.Combine(root,"profiles\\"+id+"\\payload\\"+entry.path),data);
   if(i<2&&!File.Exists(At(f,i)))Write(At(f,i),Bytes("original-"+i));
  }
  foreach(string name in extended?new[]{"KoreanLauncher.exe","RewardMenu.dll"}:new[]{"KoreanLauncher.exe"}) {
   var data=Bytes(id+"-"+name);
   m.support_files.Add(new ManifestFile{path=name,target_sha256=Program.BytesHash(data),target_size=data.Length});
   Write(Path.Combine(root,"profiles\\"+id+"\\support\\"+name),data);
  }
  string mp=Path.Combine(root,"profiles\\"+id+"\\manifest.json");Write(mp,Program.Serialize(m));
  f.Package=new Package(root,Profile(id,m.native_exe_sha256,Program.Hash(mp)));f.Package.VerifyPayload();return f;
 }
 static void Original(Fx f){for(int i=0;i<2;i++)Assert(File.ReadAllText(At(f,i))=="original-"+i,"old original "+i);for(int i=2;i<Names.Length;i++)Assert(!File.Exists(At(f,i)),"new absent "+i);Assert(!File.Exists(Path.Combine(f.Game,Program.Owned,"RewardMenu.dll")),"DLL absent");}
 static void Installed(Fx f){foreach(var e in f.Package.Data.files)Assert(Program.Hash(Path.Combine(f.Game,e.path))==e.target_sha256,"installed "+e.path);}
 static void Test(string name,Action act){act();Passed.Add(name);Console.WriteLine("PASS "+name);}
 static int Main(string[] args) {
  try {
   if(args.Length==2&&args[0]=="--interrupt") {
    var child=Make(args[1],"steam",true);
    child.Engine(delegate(string s){if(s=="Install: game/"+Prefix+Names[2])Environment.Exit(77);}).Install();return 3;
   }
   string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fx_"+Guid.NewGuid().ToString("N").Substring(0,8));
   Directory.CreateDirectory(root);
   Test("twenty_six_font_routes_steam_and_gog",delegate{
    string[] fonts={ "Sys_0006.png", "Sys_0121.png", "Sys_0125.png", "Sys_0126.png", "Sys_0127.png", "Sys_0128.png", "Sys_0123.png", "Sys_0124.png", "Reward_3x_title.png", "Reward_3x_help.png", "Speed_2x_title.png", "Speed_2x_help.png", "Sys_0018.png", "Sys_0021.png", "Sys_0024.png", "Sys_0022.png", "Sys_0017.png", "Sys_0025.png", "Sys_0129.png", "Sys_0135.png", "Sys_0119.png", "Sys_0120.png", "Sys_0116.png", "Sys_0117.png", "Sys_0118.png", "Sys_0134.png" };
    var steam=Make(Path.Combine(root,"routeSteam"),"steam",true);var gog=Make(Path.Combine(root,"routeGog"),"gog",false);
    foreach(string name in fonts) {
     string rel=Prefix+name;
     Assert(Package.RewardTexture(rel,false),"font whitelist "+name);
     Assert(Package.RewardTexture(rel,true)==(name.StartsWith("Reward_3x_")||name.StartsWith("Speed_2x_")),"new-only whitelist "+name);
     Assert(steam.Package.Content("game",rel)==Path.Combine(steam.Root,"profiles\\steam\\payload\\"+rel),"steam profile "+name);
     Assert(gog.Package.Content("game",rel)==Path.Combine(gog.Root,"profiles\\gog\\payload\\"+rel),"gog profile "+name);
    }
    Assert(!Package.RewardTexture(Prefix+"Sys_0136.png",false),"neighbor not added");
    Assert(!Package.RewardTexture("other\\Sys_0125.png",false),"directory not broadened");
    Assert(Package.RewardTexture("ff7\\workingdir\\data\\png\\cheat_speedx2.png",true)&&Package.RewardTexture("ff7\\workingdir\\data\\png\\cheat_speedx2_off.png",true),"2x icons");
    Assert(!Package.RewardTexture("ff7\\workingdir\\data\\png\\cheat_speedx3.png",false),"stock icon not added");
   });
   Test("steam_roundtrip_idempotence",delegate{
    var f=Make(Path.Combine(root,"round"),"steam",true);
    Assert((bool)Compatibility.Inspect(f.Package,f.Game)["can_install"],"compatibility fresh");
    f.Engine().Install();Installed(f);
    var state=Program.ReadJson<InstallState>(Path.Combine(f.Game,Program.Owned,Program.StateName));
    Assert(state.files.Where(e=>e.kind=="game"&&(e.path.Contains("Reward_3x") || e.path.Contains("Speed_2x"))).All(e=>!e.original_exists&&e.original_sha256==null&&e.original_backup==null),"absence state");
    f.Engine().Install();Installed(f);f.Engine().Restore();Original(f);
   });
   for(int index=2;index<Names.Length;index++){int i=index;
    Test("later_edit_refusal_"+Names[i],delegate{
     var f=Make(Path.Combine(root,"edit"+i),"steam",true);f.Engine().Install();Write(At(f,i),Bytes("foreign-edit"));
     Reject(delegate{f.Engine().Restore();},"edited new file");Assert(File.ReadAllText(At(f,i))=="foreign-edit","foreign preserved");Assert(File.ReadAllText(At(f,0))==Target(0,"steam"),"no partial restore");
     Write(At(f,i),Bytes(Target(i,"steam")));f.Engine().Restore();Original(f);
    });
    foreach(bool exact in new[]{false,true}){bool match=exact;
     Test("preexisting_"+Names[i]+"_"+match,delegate{
      var f=Make(Path.Combine(root,"pre"+i+match),"steam",true);byte[] value=Bytes(match?Target(i,"steam"):"foreign-preexisting");Write(At(f,i),value);
      Reject(delegate{f.Engine().Install();},"preexisting new file");Assert(Program.Hash(At(f,i))==Program.BytesHash(value),"preexisting preserved");Assert(File.ReadAllText(At(f,0))=="original-0","no partial install");
     });
    }
   }
   Test("gog_original_routing_roundtrip",delegate{var f=Make(Path.Combine(root,"gog"),"gog",false);f.Engine().Install();Installed(f);Assert(!File.Exists(At(f,2))&&!File.Exists(Path.Combine(f.Game,Program.Owned,"RewardMenu.dll")),"gog no extension");f.Engine().Restore();Original(f);});
   Test("gog_extension_roundtrip",delegate{var f=Make(Path.Combine(root,"gogx"),"gog",true);f.Engine().Install();Installed(f);Assert(File.Exists(Path.Combine(f.Game,Program.Owned,"RewardMenu.dll")),"gog module");f.Engine().Restore();Original(f);});
   Test("old_manifest_requires_original_restore",delegate{
    var old=Make(Path.Combine(root,"old"),"steam",false);old.Engine().Install();
    var next=Make(Path.Combine(root,"new"),"steam",true,old.Game);Reject(delegate{next.Engine().Install();},"old manifest");
    Assert(!File.Exists(At(next,2)),"no migration write");old.Engine().Restore();next.Engine().Install();Installed(next);next.Engine().Restore();Original(next);
   });
   Test("exception_rollback_absent_files",delegate{
    var f=Make(Path.Combine(root,"rollback"),"steam",true);bool once=false;
    Reject(delegate{f.Engine(delegate(string s){if(!once&&s=="Install: game/"+Prefix+Names[2]){once=true;throw new IOException("fixture injected failure");}}).Install();},"injected failure");Assert(once,"injection reached");Original(f);
   });
   Test("interrupted_install_recovery",delegate{
    string cr=Path.Combine(root,"interrupt");var f=Make(cr,"steam",true);
    var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--interrupt \""+cr+"\""){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
    using(var p=Process.Start(start)){if(!p.WaitForExit(20000))throw new Exception("fixture child timeout");Assert(p.ExitCode==77,"interrupted child");}
    Assert(File.Exists(At(f,2)),"new file created before interruption");Assert(!File.Exists(At(f,3)),"remaining file not copied");
    f.Engine().Restore();Original(f);
   });
   Test("schema_absent_scope_rejections",delegate{
    foreach(string mode in new[]{"old","hash","support"}) {
     var f=Make(Path.Combine(root,"schema"+mode),"steam",true);var m=f.Package.Data;
     string id="steam";
     if(mode=="old")m.files[0].source_absent=true;
     if(mode=="hash")m.files[2].source_sha256=new string('a',64);
     if(mode=="gog"||mode=="gogdll")id="gog";
     if(mode=="support")m.support_files[0].source_absent=true;
     if(mode=="gogdll")m.files=m.files.Take(2).ToList();
     string mp=Path.Combine(f.Root,"profiles\\"+id+"\\manifest.json");Write(mp,Program.Serialize(m));
     Reject(delegate{new Package(f.Root,Profile(id,m.native_exe_sha256,Program.Hash(mp)));},mode);
    }
   });
   var report=new {passed=Passed.Count,tests=Passed,fixture_root=root,scope="Synthetic filesystem fixtures using production installer classes; no installed-game writes and no game execution."};
   string reportPath=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fixture-results.json");File.WriteAllBytes(reportPath,Program.Serialize(report));Console.WriteLine("RESULT "+Passed.Count+" tests passed");return 0;
  } catch(Exception ex){Console.Error.WriteLine(ex.ToString());return 1;}
 }
}
}

