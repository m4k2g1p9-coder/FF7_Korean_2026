using System;
using System.IO;
using System.Collections.Generic;
namespace IndependentFF7Patch {
 internal sealed class BuildProfile {
  internal readonly string Id,Label,NativeHash,ManifestHash,LauncherSource,LauncherTarget;
  private BuildProfile(string id,string label,string native,string manifest,string source,string target){Id=id;Label=label;NativeHash=native;ManifestHash=manifest;LauncherSource=source;LauncherTarget=target;}
  internal static readonly BuildProfile[] All=new[]{
   new BuildProfile("steam","Steam","57a23d166d69e46b9e3339f779d4a3c4feb402a989fa7291d0d9b4a1953abb4b","40bf577a9b9e9f62a98d6213f434b8296345f2187b66cfb11139ae41fde286bf","b9cdad3629703883efc9d5c7427425cf6a8105746e674e4dd3df783b4f044aee","0b87677fad09fcb9ae2756e4421230f4989fea853b086a55f335739f7bd6d445"),
   new BuildProfile("gog","GOG","458539466a971406c5bfa2d02645de7e5d6dc536463bc6434ecf9edab6c527a6","18babef1c98c930abf0917c0b1a348d38c636ee039af1dbc84b7d3ff6dbaf38e","e238c582b762d43b531586284c1644ce1417ab242112c3f8f7587fdd15a9c8ee","95745d1539315831fce3d9bf46af95170536647fb9479ad3868426a6a6560b59")
  };
  internal static BuildProfile Detect(string root) {
   string exe=Program.Resolve(root,"FFVII.exe");
   if(!File.Exists(Program.Io(exe)))return null;
   string hash=Program.Hash(exe);
   foreach(var p in All)if(Program.Eq(hash,p.NativeHash))return p;
   return null;
  }
  internal static Package Select(string packageRoot,string selection) {
   string root=Compatibility.SelectRoot(selection);var p=Detect(root);
   if(p==null)throw new InvalidOperationException("지원하지 않는 실행파일입니다. 검증된 FFVII 2026 Steam/GOG x64 빌드만 지원합니다. 파일을 변경하지 않았습니다.");
   return new Package(packageRoot,p);
  }
  internal static void VerifyAll(string root){foreach(var p in All)new Package(root,p).VerifyPayload();}
  internal static Dictionary<string,object> Inspect(string packageRoot,string selection) {
   string root=Compatibility.SelectRoot(selection);var profile=Detect(root);
   if(profile==null){string exe=Program.Resolve(root,"FFVII.exe");bool exists=File.Exists(Program.Io(exe));
    return new Dictionary<string,object>{{"format",2},{"read_only",true},{"store","unsupported"},{"native_exists",exists},{"native_sha256",exists?Program.Hash(exe):null},{"native_matches",false},{"data_compatible",false},{"can_install",false},{"note","알 수 없는 실행파일입니다. Steam/GOG 이름이나 설치 경로만으로 강제 적용하지 않습니다."}};
   }
   var package=new Package(packageRoot,profile);package.VerifyPayload();
   var result=Compatibility.Inspect(package,root);result["store"]=profile.Id;result["store_label"]=profile.Label;
   string state=Program.Resolve(Program.Resolve(root,Program.Owned),Program.StateName);
   bool needsRestore=false;
   if(File.Exists(Program.Io(state))){var old=Program.ReadJson<InstallState>(state);needsRestore=old==null||(old.installed&&!Program.Eq(old.manifest_sha256,package.ManifestHash));}
   result["requires_previous_restore"]=needsRestore;
   if(needsRestore){result["can_install"]=false;result["note"]="다른 버전의 패치가 설치되어 있습니다. 해당 버전 설치기로 먼저 복원한 뒤 통합본을 설치하세요. 원본 백업은 유지하세요.";}
   return result;
  }
 }
}
