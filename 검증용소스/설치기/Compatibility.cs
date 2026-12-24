using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace IndependentFF7Patch {
 internal static class Compatibility {
  // The .NET Framework host can fail before managed Main for very deep EXE paths.
  // Data I/O still supports long paths; reserve room for the EXE and its config.
  internal const int MaxManagedPath = 240;
  internal static bool ManagedPathSafe(string root) {
   return Program.Resolve(Program.Resolve(root,Program.Owned),"KoreanLauncher.exe.config").Length<MaxManagedPath;
  }
  internal static bool LauncherFile(string path) {
   string p=Program.Relative(path);
   return Program.Eq(p,"FFVII_LAUNCHER.exe")||Program.Eq(p,"ja\\FFVII_LAUNCHER.resources.dll");
  }
  // 설치 창이 열릴 때 쓰는 Steam 설치 폴더 찾기. 레지스트리는 읽지 않는다. 찾지 못하면 빈 문자열.
  internal const string SteamGameFolder="FINAL FANTASY VII Steam Edition";
  internal static string FindSteamGame() {
   try{return FindSteamGame(SteamCandidates());}catch(Exception){return "";}
  }
  internal static List<string> SteamCandidates() {
   var list=new List<string>();
   foreach(string variable in new[]{"ProgramFiles(x86)","ProgramFiles"}) {
    string folder=Environment.GetEnvironmentVariable(variable);
    if(!String.IsNullOrEmpty(folder))list.Add(Path.Combine(folder,"Steam"));
   }
   foreach(var drive in DriveInfo.GetDrives()) {
    try {
     if(drive.DriveType!=DriveType.Fixed||!drive.IsReady)continue;
     foreach(string name in new[]{"Steam","SteamLibrary","Games\\Steam","Games\\SteamLibrary","Program Files (x86)\\Steam","Program Files\\Steam"})
      list.Add(Path.Combine(drive.RootDirectory.FullName,name));
    } catch(Exception) { }
   }
   return list;
  }
  internal static string FindSteamGame(IEnumerable<string> steamRoots) {
   var queue=new Queue<string>(steamRoots);
   var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   while(queue.Count>0) {
    try {
     string root=Path.GetFullPath(queue.Dequeue());
     if(!seen.Add(root))continue;
     string apps=Path.Combine(root,"steamapps");
     string game=Path.Combine(Path.Combine(apps,"common"),SteamGameFolder);
     if(File.Exists(Path.Combine(game,"FFVII.exe")))return game;
     string vdf=Path.Combine(apps,"libraryfolders.vdf");
     if(!File.Exists(vdf))continue;
     foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf),"\"path\"\\s+\"([^\"]+)\""))
      queue.Enqueue(m.Groups[1].Value.Replace("\\\\","\\"));
    } catch(Exception) { }
   }
   return "";
  }
  internal static string SelectRoot(string selection) {
   string p=Program.Full((selection??"").Trim().Trim('"'));
   if(File.Exists(Program.Io(p))) {
    string name=Path.GetFileName(p);
    if(!Program.Eq(name,"FFVII.exe")&&!Program.Eq(name,"FFVII_LAUNCHER.exe"))throw new InvalidOperationException("게임 폴더 또는 FFVII.exe를 지정하세요.");
    p=Program.Full(Path.GetDirectoryName(p));
   }
   if(!Directory.Exists(Program.Io(p)))throw new DirectoryNotFoundException("선택한 게임 폴더가 없습니다.");
   Program.NoReparse(p,p);return p;
  }
  internal static bool IncludeLauncher(Package package,string root) {
   string owned=Program.Resolve(root,Program.Owned);
   string state=Program.Resolve(owned,Program.StateName),journal=Program.Resolve(owned,Program.JournalName);
   if(File.Exists(Program.Io(state))) {
    var s=Program.ReadJson<InstallState>(state);
    if(s!=null&&s.installed&&s.files!=null)return s.files.Any(f=>f!=null&&f.kind=="game"&&LauncherFile(f.path));
   }
   if(File.Exists(Program.Io(journal))) {
    var j=Program.ReadJson<Journal>(journal);
    if(j!=null&&new[]{"Prepared","Applying","RollingBack","RollbackFailed"}.Contains(j.status)&&j.files!=null)
     return j.files.Any(f=>f!=null&&f.kind=="game"&&LauncherFile(f.path));
   }
   // A foreign or absent distributor launcher is never replaced by the Steam launcher.
   foreach(var f in package.Data.files.Where(f=>LauncherFile(f.path))) {
    string p=Program.Resolve(root,f.path);
    if(!File.Exists(Program.Io(p)))return false;
    string hash=Program.Hash(p);
    if(!Program.Eq(hash,f.source_sha256)&&!Program.Eq(hash,f.target_sha256))return false;
   }
   return true;
  }
  internal static Dictionary<string,object> Inspect(Package package,string selection) {
   string root=SelectRoot(selection);bool full=IncludeLauncher(package,root);
   string exe=Program.Resolve(root,"FFVII.exe");bool exists=File.Exists(Program.Io(exe));
   string native=exists?Program.Hash(exe):null;
   var mismatches=new List<object>();int checkedFiles=0;bool knownNative=Program.Eq(native,package.Data.native_exe_sha256);
   foreach(var f in package.Data.files.Where(f=>full||!LauncherFile(f.path))) {
    string p=Program.Resolve(root,f.path);string hash=File.Exists(Program.Io(p))?Program.Hash(p):null;checkedFiles++;
    bool triple=Program.Eq(f.path,"ff7\\workingdir\\data\\lang-ja\\battle\\scene.bin")&&package.Data.support_files.Any(s=>Program.Eq(s.path,"scene_triple.bin")&&Program.Eq(s.target_sha256,hash));
    if((Directory.Exists(Program.Io(p))||!package.OriginalMatches(f,File.Exists(Program.Io(p)),hash))&&!Program.Eq(hash,f.target_sha256)&&!triple)mismatches.Add(new { path=f.path, actual_sha256=hash, expected_source_sha256=f.source_sha256, expected_patch_sha256=f.target_sha256 });
   }
   return new Dictionary<string,object>{
    {"format",1},{"read_only",true},{"native_exists",exists},{"native_sha256",native},{"expected_native_sha256",package.Data.native_exe_sha256},
    {"native_matches",knownNative},{"profile",full?"translated_official_launcher":"original_distributor_launcher_preserved"},
    {"checked_game_files",checkedFiles},{"mismatches",mismatches},{"data_compatible",knownNative&&mismatches.Count==0},
    {"managed_launcher_path_safe",ManagedPathSafe(root)},{"managed_path_limit",MaxManagedPath},
    {"can_install",Environment.Is64BitOperatingSystem&&ManagedPathSafe(root)&&knownNative&&mismatches.Count==0},
    {"windows_64bit",Environment.Is64BitOperatingSystem},{"clr",Environment.Version.ToString()},
    {"existing_patch_state",File.Exists(Program.Io(Program.Resolve(Program.Resolve(root,Program.Owned),Program.StateName)))},
    {"note","데이터 일치 검사이며 실제 게임 실행 인증은 아닙니다. 기존 패치는 해당 버전 설치기로 먼저 복원하세요. GOG 원본 파일과 자동 보정기 시작은 확인했으며 실제 전투 보상은 별도 실기 확인이 필요합니다."}
   };
  }
 }
}
