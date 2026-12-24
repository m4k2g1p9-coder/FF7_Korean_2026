// Independent installer, authored for the 2026 user-translation package.
// C# 5 / .NET Framework 4.x / x64. No old patch code or helper is used.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace IndependentFF7Patch
{
    public sealed class Manifest
    {
        public int format;
        public string native_exe_sha256;
        public List<ManifestFile> files;
        public List<ManifestFile> support_files;
    }
    public sealed class ManifestFile
    {
        public string path;
        public string source_sha256;
        public bool source_absent;
        public string target_sha256;
        public long target_size;
    }
    public sealed class StateEntry
    {
        public string kind, path, original_sha256, original_backup, target_sha256;
        public bool original_exists;
        public long target_size;
    }
    public sealed class InstallState
    {
        public int format = 1;
        public string game_root, native_exe_sha256, manifest_sha256, updated_utc;
        public bool installed;
        public List<StateEntry> files = new List<StateEntry>();
    }
    public sealed class ActionEntry
    {
        public string kind, path, before_sha256, before_backup, after_sha256, after_staged;
        public bool before_exists, after_exists;
    }
    public sealed class Journal
    {
        public int format = 1;
        public string transaction, operation, status, game_root, manifest_sha256;
        public string previous_state_backup, previous_state_sha256, proposed_state_backup, proposed_state_sha256;
        public bool previous_state_exists;
        public List<ActionEntry> files = new List<ActionEntry>();
        public List<string> errors = new List<string>();
    }
    internal sealed class PlannedFile
    {
        internal string Kind, Relative, Destination, Source, BeforeHash, AfterHash;
        internal bool BeforeExists, AfterExists;
        internal StateEntry Original;
    }
    // Shared with the runtime watcher. A killed process abandons the mutex, so recovery remains possible.
    internal sealed class RuntimeInstallGate : IDisposable
    {
        private readonly Mutex mutex;
        internal RuntimeInstallGate(string root)
        {
            string key;
            using (SHA256 h = SHA256.Create()) key = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(Path.Combine(root, "FFVII.exe")).ToUpperInvariant()))).Replace("-", "").Substring(0, 16);
            mutex = new Mutex(false, "Local\\FF7KoreanInstall_" + key);
            bool acquired;
            try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) { mutex.Dispose(); throw new InvalidOperationException("한글 보정기 또는 다른 설치/복원이 실행 중입니다. 종료 후 다시 시도하세요."); }
            try
            {
                // Older installed watchers predate the shared gate; refuse them as well.
                try { using (Mutex prior = Mutex.OpenExisting("Local\\FF7Korean2026_" + key)) { throw new InvalidOperationException("기존 한글 보정기를 종료한 뒤 설치/복원하세요."); } }
                catch (WaitHandleCannotBeOpenedException) { }
            }
            catch { mutex.ReleaseMutex(); mutex.Dispose(); throw; }
        }
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    internal static class Program
    {
        internal const string Owned = "KoreanPatch2026Independent";
        internal const string StateName = "installer-state.json";
        internal const string JournalName = "installer-journal.json";
        internal static readonly string TestBase = Path.Combine(Path.GetTempPath(),"FF7KoreanInstallerTests");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Digest = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 128 };

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 0)
                {
                    if (args.Length == 2 && (args[0] == "--install" || args[0] == "--restore")) {
                        string selected=Compatibility.SelectRoot(args[1]);
                        Engine engine=new Engine(BuildProfile.Select(AppDomain.CurrentDomain.BaseDirectory,selected),selected,Console.WriteLine);
                        if(args[0]=="--install")engine.Install();else engine.Restore();
                        return 0;
                    }
                    if (args.Length == 2 && args[0] == "--check") {
                        var report=BuildProfile.Inspect(AppDomain.CurrentDomain.BaseDirectory,args[1]);Console.WriteLine(Json.Serialize(report));
                        return (bool)report["can_install"]?0:2;
                    }
                    if (args.Length == 1 && args[0] == "--self-test")
                    {
                        BuildProfile.VerifyAll(AppDomain.CurrentDomain.BaseDirectory);
                        Console.WriteLine("PASS: manifest schema, safe paths, all payload/support hashes and sizes. No writes.");
                        return 0;
                    }
                    if (args.Length != 2 || (args[0] != "--install-test" && args[0] != "--restore-test"))
                        throw new InvalidOperationException("지원 인수: --self-test, --check <게임 폴더 또는 실행파일>, --install-test <절대 fixture 경로>, --restore-test <절대 fixture 경로>");
                    string root = CheckTestRoot(args[1]);
                    Engine e = new Engine(BuildProfile.Select(AppDomain.CurrentDomain.BaseDirectory,root), root, Console.WriteLine);
                    if (args[0] == "--install-test") e.Install(); else e.Restore();
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new InstallerForm());
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL: " + ex.Message);
                if (args.Length == 0) MessageBox.Show(ex.Message, "설치기 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        internal static string Full(string p)
        {
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase)) p = p.Substring(4);
            string full = Path.GetFullPath(p), volume = Path.GetPathRoot(full);
            return full.Length == volume.Length ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        // Call only at I/O boundaries. Security checks and persisted paths use
        // ordinary canonical paths; the prefix never enters a relative path.
        internal static string Io(string path)
        {
            string p = Full(path);
            return p.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;
        }
        internal static bool Under(string root, string p)
        {
            return Full(p).StartsWith(Full(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !Eq(Full(root), Full(p));
        }
        internal static string CheckTestRoot(string root)
        {
            if (!Path.IsPathRooted(root)) throw new InvalidOperationException("CLI 테스트 경로는 절대 경로여야 합니다.");
            string p = Full(root), guard = Full(TestBase);
            if (!Under(guard, p)) throw new InvalidOperationException("CLI 설치/복원은 installer_test 아래의 fixture 하위 폴더에서만 허용합니다.");
            NoReparse(guard, p);
            return p;
        }
        internal static string Relative(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(":"))
                throw new InvalidOperationException("안전하지 않은 상대 경로: " + path);
            string p = path.Replace('/', '\\');
            string[] parts = p.Split('\\');
            foreach (string part in parts)
            {
                string stem = part.Split('.')[0].TrimEnd(' ');
                if (part.Length == 0 || part == "." || part == ".." || part.EndsWith(".") || part.EndsWith(" ")
                    || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Any(c => c < 32)
                    || Regex.IsMatch(stem, @"\A(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])\z", RegexOptions.IgnoreCase))
                    throw new InvalidOperationException("안전하지 않은 상대 경로: " + path);
            }
            return p;
        }
        internal static void AllowedContent(string path, bool support)
        {
            string p = Relative(path), name = Path.GetFileName(p).ToLowerInvariant(), ext = Path.GetExtension(p).ToLowerInvariant();
            string[] forbiddenParts = { "save", "saves", "savedata", "savegame", "savegames", "profile", "profiles", "config", "configs", "settings", "userdata", "drm" };
            if (p.Split('\\').Any(part => forbiddenParts.Contains(part.ToLowerInvariant()))
                || (new[] { ".ff7", ".sav", ".save", ".cfg", ".ini", ".config" }.Contains(ext) && !(support && Eq(p,"KoreanLauncher.exe.config")))
                || (ext == ".exe" && !((support && Eq(p, "KoreanLauncher.exe")) || (!support && Eq(p, "FFVII_LAUNCHER.exe"))))
                || new[] { "config", "settings", "preferences" }.Contains(Path.GetFileNameWithoutExtension(name))
                || name.StartsWith("steam_api") || name.StartsWith("steamclient")
                || name.StartsWith("ali213") || name.StartsWith("codex64") || name.StartsWith("steam_emu"))
                throw new InvalidOperationException("세이브/설정/DRM/실행파일은 설치 대상이 될 수 없습니다: " + path);
        }
        internal static string Resolve(string root, string rel)
        {
            string p = Path.GetFullPath(Path.Combine(root, Relative(rel)));
            if (!Under(root, p)) throw new InvalidOperationException("대상 폴더 밖의 경로를 거부했습니다: " + rel);
            NoReparse(root, p);
            return p;
        }
        internal static void NoReparse(string root, string path)
        {
            string r = Full(root), p = Full(path);
            if (!String.Equals(r, p, StringComparison.OrdinalIgnoreCase) && !Under(r, p))
                throw new InvalidOperationException("경로 범위를 벗어났습니다: " + p);
            for (string q = p; q != null; q = Path.GetDirectoryName(q))
            {
                // Inspect even ancestors above root and dangling links. Exists() can
                // hide dangling reparse points and access errors.
                try
                {
                    if ((File.GetAttributes(Io(q)) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("링크/재분석 지점을 통과하는 경로를 거부했습니다: " + q);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
        internal static void NeedHash(string h, string label)
        {
            if (h == null || !Digest.IsMatch(h)) throw new InvalidOperationException("유효하지 않은 SHA256: " + label);
        }
        internal static bool Eq(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        internal static string Hash(string path)
        {
            using (FileStream f = new FileStream(Io(path), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 s = SHA256.Create()) return Hex(s.ComputeHash(f));
        }
        internal static string BytesHash(byte[] b) { using (SHA256 s = SHA256.Create()) return Hex(s.ComputeHash(b)); }
        private static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
        internal static byte[] Serialize(object o) { return Utf8.GetBytes(Json.Serialize(o)); }
        internal static T ReadJson<T>(string path)
        {
            NoReparse(Path.GetPathRoot(Path.GetFullPath(path)), path);
            if (new FileInfo(Io(path)).Length > 64 * 1024 * 1024) throw new InvalidOperationException("JSON 파일이 너무 큽니다: " + path);
            return Json.Deserialize<T>(File.ReadAllText(Io(path), Utf8));
        }
        internal static void VerifiedCopy(string source, string destination, string expected)
        {
            NoReparse(Path.GetPathRoot(Path.GetFullPath(source)), source);
            NoReparse(Path.GetPathRoot(Path.GetFullPath(destination)), destination);
            Directory.CreateDirectory(Io(Path.GetDirectoryName(destination)));
            using (FileStream input = new FileStream(Io(source), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (FileStream output = new FileStream(Io(destination), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { input.CopyTo(output); output.Flush(true); }
            if (!Eq(Hash(destination), expected)) throw new IOException("복사 해시 불일치: " + destination);
        }
        // Single-file replacement stays on the destination volume. No delete/move
        // fallback is used when File.Replace fails; the transaction rolls back.
        internal static void AtomicBytes(string root, string destination, byte[] data)
        {
            NoReparse(root, destination);
            Directory.CreateDirectory(Io(Path.GetDirectoryName(destination)));
            string temp = Path.Combine(Path.GetDirectoryName(destination), ".np-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
            bool created = false;
            try
            {
                using (FileStream f = new FileStream(Io(temp), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { created = true; f.Write(data, 0, data.Length); f.Flush(true); }
                NoReparse(root, destination);
                if (File.Exists(Io(destination))) File.Replace(Io(temp), Io(destination), null); else File.Move(Io(temp), Io(destination));
            }
            finally { if (created) { NoReparse(root, temp); if (File.Exists(Io(temp))) File.Delete(Io(temp)); } }
        }
        internal static void AtomicCopy(string root, string source, string destination, string expected)
        {
            NoReparse(root, destination);
            Directory.CreateDirectory(Io(Path.GetDirectoryName(destination)));
            string temp = Path.Combine(Path.GetDirectoryName(destination), ".np-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
            bool created = false;
            try
            {
                NoReparse(Path.GetPathRoot(Path.GetFullPath(source)), source);
                using (FileStream input = new FileStream(Io(source), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileStream output = new FileStream(Io(temp), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { created = true; input.CopyTo(output); output.Flush(true); }
                if (!Eq(Hash(temp), expected)) throw new IOException("복사 해시 불일치: " + temp);
                NoReparse(root, destination);
                if (File.Exists(Io(destination))) File.Replace(Io(temp), Io(destination), null); else File.Move(Io(temp), Io(destination));
                if (!Eq(Hash(destination), expected)) throw new IOException("교체 후 해시 불일치: " + destination);
            }
            finally { if (created) { NoReparse(root, temp); if (File.Exists(Io(temp))) File.Delete(Io(temp)); } }
        }
    }

    internal sealed class Package
    {
        internal readonly string Root, ManifestHash;
        internal readonly BuildProfile Profile;
        internal readonly Manifest Data;
        internal Package(string root, BuildProfile profile)
        {
            Root = Program.Full(root); Profile=profile;
            string manifest = Program.Resolve(Root, "profiles\\"+profile.Id+"\\manifest.json");
            if (!File.Exists(Program.Io(manifest))) throw new InvalidOperationException("설치기와 같은 폴더에 profiles 및 common 폴더가 필요합니다.");
            Data = Program.ReadJson<Manifest>(manifest);
            ManifestHash = Program.Hash(manifest);
            if(!Program.Eq(ManifestHash,profile.ManifestHash))throw new InvalidOperationException("판본별 매니페스트 무결성 실패: "+profile.Label);
            if (Data == null || Data.format != 1 || Data.files == null || Data.files.Count == 0)
                throw new InvalidOperationException("지원하지 않거나 비어 있는 패키지 매니페스트입니다.");
            Program.NeedHash(Data.native_exe_sha256, "native_exe_sha256");
            if(!Program.Eq(Data.native_exe_sha256,profile.NativeHash))throw new InvalidOperationException("판본과 실행파일 해시 불일치");
            if (Data.support_files == null) Data.support_files = new List<ManifestFile>();
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ManifestFile f in Data.files)
            {
                Check(f, false);
                if (f.source_absent) {
                    if (!RewardTexture(f.path, true) || f.source_sha256 != null)
                        throw new InvalidOperationException("원본 부재를 허용하지 않는 파일입니다: " + f.path);
                } else Program.NeedHash(f.source_sha256, f.path + " source");
                if (Program.Eq(f.path,"FFVII_LAUNCHER.exe") && (!Program.Eq(f.source_sha256,profile.LauncherSource) || !Program.Eq(f.target_sha256,profile.LauncherTarget))) throw new InvalidOperationException("지원하는 공식 런처 번역본 해시와 다릅니다.");
                if (f.path.Split('\\')[0].Equals(Program.Owned, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("게임 payload가 설치기 메타데이터 영역을 가리킵니다: " + f.path);
                if (!paths.Add("game/" + f.path)) throw new InvalidOperationException("중복 대상 경로: " + f.path);
            }
            foreach (ManifestFile f in Data.support_files)
            {
                Check(f, true);
                if (f.source_absent) throw new InvalidOperationException("지원 파일에는 source_absent를 사용할 수 없습니다: " + f.path);
                string first = f.path.Split('\\')[0];
                if (first.Equals("Backups", StringComparison.OrdinalIgnoreCase) || first.StartsWith("installer-", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("지원 파일이 백업/상태 영역을 가리킵니다: " + f.path);
                if (!paths.Add("support/" + f.path)) throw new InvalidOperationException("중복 지원 파일: " + f.path);
            }
            // Reject file/directory prefix collisions before creating any paths.
            foreach (string a in paths)
                foreach (string b in paths)
                    if (!Program.Eq(a, b) && b.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("파일/폴더 경로 충돌: " + a + " / " + b);
        }
        private static void Check(ManifestFile f, bool support)
        {
            if (f == null) throw new InvalidOperationException("매니페스트에 null 파일 항목이 있습니다.");
            f.path = Program.Relative(f.path); Program.AllowedContent(f.path, support);
            Program.NeedHash(f.target_sha256, f.path + " target");
            if (f.target_size < 0) throw new InvalidOperationException("음수 파일 크기: " + f.path);
        }
        internal static bool RewardTexture(string path, bool newOnly) {
            string p = Program.Relative(path);
            if (Program.Eq(p, @"ff7\workingdir\data\png\cheat_speedx2.png") || Program.Eq(p, @"ff7\workingdir\data\png\cheat_speedx2_off.png")) return true;
            const string prefix = @"ff7\workingdir\data\layout_pc\system\jp\";
            if (Program.Eq(p, prefix + "Reward_3x_title.png") || Program.Eq(p, prefix + "Reward_3x_help.png") ||
                Program.Eq(p, prefix + "Speed_2x_title.png") || Program.Eq(p, prefix + "Speed_2x_help.png")) return true;
            if (newOnly) return false;
            return new[] { "Sys_0006.png", "Sys_0121.png", "Sys_0125.png", "Sys_0126.png",
                "Sys_0127.png", "Sys_0128.png", "Sys_0123.png", "Sys_0124.png", "Sys_0018.png",
                "Sys_0021.png", "Sys_0024.png", "Sys_0022.png", "Sys_0017.png", "Sys_0025.png",
                "Sys_0129.png", "Sys_0135.png", "Sys_0119.png", "Sys_0120.png",
                "Sys_0116.png", "Sys_0117.png", "Sys_0118.png", "Sys_0134.png" }
                .Any(name => Program.Eq(p, prefix + name));
        }
        internal bool OriginalMatches(ManifestFile f, bool exists, string hash) {
            return f.source_absent ? !exists && hash == null : exists && Program.Eq(hash, f.source_sha256);
        }
        internal bool OriginalOnDisk(ManifestFile f, string path) {
            bool exists = File.Exists(Program.Io(path));
            return !Directory.Exists(Program.Io(path)) && OriginalMatches(f, exists, exists ? Program.Hash(path) : null);
        }
        internal string Content(string kind, string rel) {
            string path=Program.Relative(rel);
            bool specific=(kind=="game"&&Program.Eq(path,"FFVII_LAUNCHER.exe"))||(kind=="support"&&(Program.Eq(path,"KoreanLauncher.exe")||Program.Eq(path,"runtime.json")));
            if ((kind == "game" && RewardTexture(path, false)) || (kind == "support" && Program.Eq(path, "RewardMenu.dll")))
                specific = true;
            string prefix=specific?"profiles\\"+Profile.Id+"\\":"common\\";
            return Program.Resolve(Root,prefix+(kind=="game"?"payload\\":"support\\")+path);
        }
        internal void VerifyPayload()
        {
            List<string> failures = new List<string>();
            foreach (string kind in new[] { "game", "support" })
                foreach (ManifestFile f in kind == "game" ? Data.files : Data.support_files)
                {
                    string path = Content(kind, f.path);
                    if (!File.Exists(Program.Io(path)) || new FileInfo(Program.Io(path)).Length != f.target_size || !Program.Eq(Program.Hash(path), f.target_sha256))
                        failures.Add(kind + "/" + f.path);
                }
            if (failures.Count != 0) throw new InvalidOperationException("패키지 payload/support 무결성 실패:\r\n" + String.Join("\r\n", failures));
        }
        internal ManifestFile Entry(string kind, string path)
        {
            List<ManifestFile> list = kind == "game" ? Data.files : kind == "support" ? Data.support_files : null;
            if (list == null) throw new InvalidOperationException("알 수 없는 journal 파일 종류: " + kind);
            ManifestFile f = list.SingleOrDefault(x => Program.Eq(x.path, Program.Relative(path)));
            if (f == null) throw new InvalidOperationException("매니페스트에 없는 상태/journal 경로: " + path);
            return f;
        }
    }

    internal sealed class Engine
    {
        private readonly Package package;
        private readonly string root, owned, statePath, journalPath;
        private readonly Action<string> log;
        private readonly List<ManifestFile> gameFiles;
        internal Engine(Package p, string game, Action<string> logger)
        {
            package = p; root = Program.Full(game); owned = Program.Resolve(root, Program.Owned);
            statePath = Program.Resolve(owned, Program.StateName); journalPath = Program.Resolve(owned, Program.JournalName);
            log = logger;
            log("자동 감지: "+package.Profile.Label+" / 해당 판본의 런처·보정기 설정 선택");
            bool launcher=Compatibility.IncludeLauncher(package,root);
            gameFiles=package.Data.files.Where(f=>launcher||!Compatibility.LauncherFile(f.path)).ToList();
        }
        private string Destination(string kind, string path)
        {
            package.Entry(kind, path);
            if(kind=="game"&&!gameFiles.Any(f=>Program.Eq(f.path,path)))throw new InvalidOperationException("선택한 설치 범위 밖의 경로입니다: "+path);
            return Program.Resolve(kind == "game" ? root : owned, path);
        }
        private string Backup(string path)
        {
            string rel = Program.Relative(path);
            if (!rel.StartsWith("Backups\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("백업 영역 밖의 경로: " + rel);
            return Program.Resolve(owned, rel);
        }
        private void Native()
        {
            EnsureGameStopped(root);
            if(!Compatibility.ManagedPathSafe(root))throw new InvalidOperationException("게임 설치 경로가 너무 깊어 .NET 보정기가 실행되지 않을 수 있습니다. 구매처의 이동 기능으로 게임을 짧은 경로로 옮긴 뒤 다시 검사하세요. 파일은 변경하지 않았습니다.");
            string exe = Program.Resolve(root, "FFVII.exe");
            string unsupported = "지원하지 않는 게임 버전입니다. 이 패키지는 검증된 FFVII 2026 Steam/GOG x64 실행파일만 지원합니다. 배포판 이름이 같아도 파일이 다르면 적용할 수 없습니다.";
            if (!File.Exists(Program.Io(exe))) throw new InvalidOperationException(unsupported + "\r\n선택한 폴더에 FFVII.exe가 없습니다: " + root);
            try
            {
                using (FileStream f = new FileStream(Program.Io(exe), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (BinaryReader b = new BinaryReader(f))
                {
                    if (f.Length < 64 || b.ReadUInt16() != 0x5A4D) throw new InvalidDataException();
                    f.Position = 0x3C; long pe = b.ReadUInt32();
                    if (pe < 64 || pe > f.Length - 26) throw new InvalidDataException();
                    f.Position = pe;
                    if (b.ReadUInt32() != 0x00004550 || b.ReadUInt16() != 0x8664) throw new InvalidDataException();
                    f.Position = pe + 24;
                    if (b.ReadUInt16() != 0x20B) throw new InvalidDataException();
                }
            }
            catch (InvalidDataException) { throw new InvalidOperationException(unsupported + "\r\nFFVII.exe의 AMD64 PE32+ 형식이 일치하지 않습니다."); }
            if (!Program.Eq(Program.Hash(exe), package.Data.native_exe_sha256))
                throw new InvalidOperationException(unsupported + "\r\nFFVII.exe SHA256이 패키지가 지원하는 원본과 다릅니다. 실행파일은 변경하지 않았습니다.");
            log("2026 x64 실행파일 해시 확인 완료 (읽기 전용).");
        }
        internal static void EnsureGameStopped(string gameRoot)
        {
            foreach (string name in new[] { "FFVII", "FFVII_LAUNCHER" })
                foreach (Process process in Process.GetProcessesByName(name))
                    using (process)
                    {
                        string image;
                        try
                        {
                            if (process.HasExited) continue;
                            image = process.MainModule.FileName;
                        }
                        catch (InvalidOperationException)
                        {
                            if (process.HasExited) continue;
                            throw new InvalidOperationException("실행 중인 " + name + " 프로세스의 경로를 확인하지 못했습니다. 게임/공식 런처를 직접 종료한 뒤 다시 시도하세요.");
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                            if (process.HasExited) continue;
                            throw new InvalidOperationException("실행 중인 " + name + " 프로세스의 경로를 읽을 수 없습니다. 게임/공식 런처를 직접 종료한 뒤 다시 시도하세요.");
                        }
                        if (Program.Eq(Program.Full(image), Program.Full(Path.Combine(gameRoot, name + ".exe"))))
                            throw new InvalidOperationException("선택한 게임 폴더의 " + name + ".exe가 실행 중입니다. 게임과 공식 런처를 직접 종료한 뒤 다시 시도하세요. 설치기는 프로세스를 자동 종료하지 않습니다.");
                    }
        }
        private InstallState State()
        {
            Program.NoReparse(owned, statePath);
            if (Directory.Exists(Program.Io(statePath))) throw new InvalidOperationException("상태 파일 대신 폴더가 있습니다: " + statePath);
            if (!File.Exists(Program.Io(statePath))) return null;
            InstallState state = ValidateState(Program.ReadJson<InstallState>(statePath));
            if (!Program.Eq(state.manifest_sha256, package.ManifestHash))
                foreach (StateEntry e in state.files)
                    if (!Matches(Destination(e.kind, e.path), e.original_exists, e.original_sha256))
                        throw new InvalidOperationException("이전 패키지가 완전히 복원된 상태가 아닙니다: " + e.path);
            return state;
        }
        private InstallState ValidateState(InstallState s)
        {
            if (s == null || s.format != 1 || !Program.Eq(s.game_root, root) || s.files == null)
                throw new InvalidOperationException("설치 상태 파일이 유효하지 않습니다. 덮어쓰지 않고 중단합니다: " + statePath);
            bool retired = !Program.Eq(s.manifest_sha256, package.ManifestHash);
            if ((retired && s.installed) || !Program.Eq(s.native_exe_sha256, package.Data.native_exe_sha256))
                throw new InvalidOperationException("다른 패키지의 설치 상태입니다. 해당 패키지 설치기로 먼저 복원해 주세요. 백업: " + owned);
            Program.NeedHash(s.manifest_sha256, "state manifest");
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (StateEntry e in s.files)
            {
                if (e == null) throw new InvalidOperationException("null 상태 항목");
                e.path = Program.Relative(e.path);
                ManifestFile f = package.Entry(e.kind, e.path);
                if (!ids.Add(e.kind + "/" + e.path) || (!retired && (!Program.Eq(e.target_sha256, f.target_sha256) || e.target_size != f.target_size)))
                    throw new InvalidOperationException("상태 항목이 현재 매니페스트와 다릅니다: " + e.path);
                Program.NeedHash(e.target_sha256, e.path + " target");
                if (e.kind == "game" && !package.OriginalMatches(f, e.original_exists, e.original_sha256))
                    throw new InvalidOperationException("원본 게임 백업 상태가 유효하지 않습니다: " + e.path);
                if (e.original_exists)
                {
                    Program.NeedHash(e.original_sha256, e.path + " original");
                    if (e.kind == "support" && !Program.Eq(e.original_sha256, retired ? e.target_sha256 : f.target_sha256))
                        throw new InvalidOperationException("지원 파일의 원본 해시가 허용된 파일과 다릅니다: " + e.path);
                    string rel = Program.Relative(e.original_backup);
                    string[] parts = rel.Split('\\');
                    if (parts.Length < 5 || !Program.Eq(parts[0], "Backups") || !TransactionId(parts[1])
                        || !Program.Eq(rel, "Backups\\" + parts[1] + "\\before\\" + e.kind + "\\" + e.path))
                        throw new InvalidOperationException("원본 백업 경로가 파일과 일치하지 않습니다: " + e.path);
                    string backup = Backup(e.original_backup);
                    if (!File.Exists(Program.Io(backup)) || !Program.Eq(Program.Hash(backup), e.original_sha256))
                        throw new InvalidOperationException("원본 백업이 없거나 해시가 다릅니다. 원본을 임의로 대체하지 마세요: " + backup);
                }
                else if (e.original_backup != null || e.original_sha256 != null)
                    throw new InvalidOperationException("존재하지 않은 원본의 백업 메타데이터: " + e.path);
            }
            if ((!retired && ids.Count != gameFiles.Count + package.Data.support_files.Count)
                || (retired && gameFiles.Any(f => !ids.Contains("game/" + f.path) && !package.OriginalOnDisk(f, Program.Resolve(root,f.path)))))
                throw new InvalidOperationException("설치 상태의 파일 개수가 매니페스트와 다릅니다.");
            return s;
        }
        private Journal Pending()
        {
            Program.NoReparse(owned, journalPath);
            if (Directory.Exists(Program.Io(journalPath))) throw new InvalidOperationException("journal 파일 대신 폴더가 있습니다: " + journalPath);
            if (!File.Exists(Program.Io(journalPath))) return null;
            Journal j = Program.ReadJson<Journal>(journalPath);
            if (j == null || j.format != 1 || !Program.Eq(j.game_root, root) || j.files == null || !TransactionId(j.transaction))
                throw new InvalidOperationException("journal이 유효하지 않거나 다른 패키지의 기록입니다: " + journalPath);
            if (!Program.Eq(j.manifest_sha256, package.ManifestHash))
            {
                InstallState restored = State();
                if ((j.status == "Committed" || j.status == "RolledBack") && restored != null && !restored.installed
                    && Program.Eq(restored.manifest_sha256, j.manifest_sha256)) return null;
                throw new InvalidOperationException("다른 패키지의 미복원 기록입니다. 해당 패키지 설치기로 먼저 복원하세요.");
            }
            if (j.status == "Committed" || j.status == "RolledBack") return null;
            if (!new[] { "Prepared", "Applying", "RollingBack", "RollbackFailed" }.Contains(j.status))
                throw new InvalidOperationException("알 수 없는 journal 상태: " + j.status);
            if (j.operation != "Install" && j.operation != "Restore") throw new InvalidOperationException("알 수 없는 journal 작업");
            string prefix = "Backups\\" + j.transaction + "\\";
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ActionEntry a in j.files)
            {
                if (a == null) throw new InvalidOperationException("null journal 항목");
                a.path = Program.Relative(a.path);
                Destination(a.kind, a.path);
                if (!seen.Add(a.kind + "/" + a.path)) throw new InvalidOperationException("journal 중복 대상: " + a.path);
                if (a.before_exists) { Program.NeedHash(a.before_sha256, a.path); JournalPath(a.before_backup, prefix + "before\\" + a.kind + "\\" + a.path); }
                else if (a.before_sha256 != null || a.before_backup != null) throw new InvalidOperationException("부재 파일의 before 메타데이터");
                if (a.after_exists) { Program.NeedHash(a.after_sha256, a.path); JournalPath(a.after_staged, prefix + "after\\" + a.kind + "\\" + a.path); }
                else if (a.after_sha256 != null || a.after_staged != null) throw new InvalidOperationException("부재 파일의 after 메타데이터");
            }
            if (seen.Count != gameFiles.Count + package.Data.support_files.Count)
                throw new InvalidOperationException("journal 항목 수가 현재 매니페스트와 다릅니다.");
            if (j.previous_state_exists) { JournalPath(j.previous_state_backup, prefix + "previous-state.json"); Program.NeedHash(j.previous_state_sha256, "previous state"); }
            else if (j.previous_state_backup != null || j.previous_state_sha256 != null) throw new InvalidOperationException("부재 상태의 previous 메타데이터");
            JournalPath(j.proposed_state_backup, prefix + "proposed-state.json"); Program.NeedHash(j.proposed_state_sha256, "proposed state");
            ValidateRecoveryStates(j);
            return j;
        }
        private static bool TransactionId(string id)
        {
            return Regex.IsMatch(id ?? "", @"\A[0-9]{8}_[0-9]{6}_[0-9]{3}_[a-f0-9]{8}\z");
        }
        private void JournalPath(string actual, string expected)
        {
            if (!Program.Eq(Program.Relative(actual), expected)) throw new InvalidOperationException("journal 백업 경로 불일치");
            Backup(actual);
        }
        private InstallState Snapshot(string path, string hash)
        {
            string file = Backup(path);
            if (!Matches(file, true, hash)) throw new InvalidOperationException("트랜잭션 상태 백업 해시 불일치: " + path);
            return ValidateState(Program.ReadJson<InstallState>(file));
        }
        private static bool SameOriginal(StateEntry a, StateEntry b)
        {
            return a.original_exists == b.original_exists && Program.Eq(a.original_sha256, b.original_sha256)
                && Program.Eq(a.original_backup, b.original_backup);
        }
        private void ValidateRecoveryStates(Journal j)
        {
            InstallState previous = j.previous_state_exists ? Snapshot(j.previous_state_backup, j.previous_state_sha256) : null;
            InstallState proposed = Snapshot(j.proposed_state_backup, j.proposed_state_sha256);
            if (proposed.installed != (j.operation == "Install") || (j.operation == "Restore" && (previous == null || !previous.installed)))
                throw new InvalidOperationException("journal 작업과 설치 상태가 일치하지 않습니다.");
            foreach (ActionEntry a in j.files)
            {
                ManifestFile f = package.Entry(a.kind, a.path);
                StateEntry next = proposed.files.Single(e => e.kind == a.kind && Program.Eq(e.path, a.path));
                StateEntry prior = previous != null && previous.installed ? previous.files.Single(e => e.kind == a.kind && Program.Eq(e.path, a.path)) : null;
                if (j.operation == "Install")
                {
                    if (!a.after_exists || !Program.Eq(a.after_sha256, f.target_sha256)
                        || (a.kind == "game" && !(package.OriginalMatches(f, a.before_exists, a.before_sha256) || (prior != null && a.before_exists && (Program.Eq(a.before_sha256, f.target_sha256) || IsKnownRewardTriple(a.kind, a.path, a.before_sha256)))))
                        || (a.kind == "support" && a.before_exists && !Program.Eq(a.before_sha256, f.target_sha256)))
                        throw new InvalidOperationException("설치 journal 해시가 매니페스트와 다릅니다: " + a.path);
                    if (prior != null ? !SameOriginal(prior, next) :
                        next.original_exists != a.before_exists || !Program.Eq(next.original_sha256, a.before_sha256) || !Program.Eq(next.original_backup, a.before_backup))
                        throw new InvalidOperationException("설치 journal 원본 상태 불일치: " + a.path);
                }
                else if (!a.before_exists || !(Program.Eq(a.before_sha256, f.target_sha256) || IsKnownRewardTriple(a.kind, a.path, a.before_sha256))
                    || a.after_exists != prior.original_exists || !Program.Eq(a.after_sha256, prior.original_sha256) || !SameOriginal(prior, next))
                    throw new InvalidOperationException("복원 journal 해시/원본 상태 불일치: " + a.path);
            }
        }
        private FileStream Lock()
        {
            Program.NoReparse(root, owned); Directory.CreateDirectory(Program.Io(owned));
            return new FileStream(Program.Io(Program.Resolve(owned, "installer-lock")), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        private static bool Matches(string path, bool exists, string hash)
        {
            Program.NoReparse(Path.GetPathRoot(Path.GetFullPath(path)), path);
            return exists ? File.Exists(Program.Io(path)) && Program.Eq(Program.Hash(path), hash) : !File.Exists(Program.Io(path)) && !Directory.Exists(Program.Io(path));
        }
        private bool IsKnownRewardTriple(string kind, string path, string hash)
        {
            const string scene = @"ff7\workingdir\data\lang-ja\battle\scene.bin";
            if (kind != "game" || !Program.Eq(path, scene)) return false;
            ManifestFile normal = package.Data.support_files.SingleOrDefault(f => Program.Eq(f.path, "scene_normal.bin"));
            ManifestFile triple = package.Data.support_files.SingleOrDefault(f => Program.Eq(f.path, "scene_triple.bin"));
            ManifestFile target = package.Entry("game", scene);
            return normal != null && triple != null && Program.Eq(normal.target_sha256, target.target_sha256)
                && normal.target_size == target.target_size && triple.target_size == target.target_size
                && !Program.Eq(triple.target_sha256, normal.target_sha256) && Program.Eq(hash, triple.target_sha256);
        }
        private static void Failures(List<string> bad, string title, string backup)
        {
            if (bad.Count != 0) throw new InvalidOperationException(title + "\r\n" + String.Join("\r\n", bad)
                + "\r\n알 수 없는 변경 파일은 덮어쓰지 않았습니다. 다른 모드/수정본의 원래 백업을 되돌리거나 구매처의 파일 검증/복구 기능으로 지원 원본을 복구한 뒤 다시 시도하세요. 세이브/설정은 건드리지 마세요.\r\n이 설치기의 원본 백업: " + backup);
        }
        private List<PlannedFile> InstallPlan(InstallState old)
        {
            List<PlannedFile> list = new List<PlannedFile>(); List<string> bad = new List<string>();
            foreach (string kind in new[] { "game", "support" })
                foreach (ManifestFile f in kind == "game" ? gameFiles : package.Data.support_files)
                {
                    string path = Destination(kind, f.path); bool exists = File.Exists(Program.Io(path));
                    string hash = exists ? Program.Hash(path) : null;
                    StateEntry prior = old != null && old.installed ? old.files.Single(e => e.kind == kind && Program.Eq(e.path, f.path)) : null;
                    if (Directory.Exists(Program.Io(path))) bad.Add(kind + "/" + f.path + " (파일 대신 폴더)");
                    else if (kind == "game")
                    {
                        if (!package.OriginalMatches(f, exists, hash) && !(exists && Program.Eq(hash, f.target_sha256))
                            && !(prior != null && exists && IsKnownRewardTriple(kind, f.path, hash)))
                            bad.Add(f.path + " (없거나 알 수 없는 수정본)");
                        else if (prior == null && exists && Program.Eq(hash, f.target_sha256) && !package.OriginalMatches(f, exists, hash))
                            bad.Add(f.path + " (이미 패치되었으나 검증 가능한 원본 백업/상태가 없음)");
                    }
                    else if (exists && !Program.Eq(hash, f.target_sha256)) bad.Add(Program.Owned + "/" + f.path + " (알 수 없는 지원 파일 변경)");
                    list.Add(new PlannedFile { Kind = kind, Relative = f.path, Destination = path,
                        Source = package.Content(kind, f.path), BeforeExists = exists, BeforeHash = hash,
                        AfterExists = true, AfterHash = f.target_sha256, Original = prior });
                }
            Failures(bad, "설치 전 전체 검사 실패:", Path.Combine(owned, "Backups"));
            return list;
        }
        internal void Install()
        {
            using (RuntimeInstallGate runtime = new RuntimeInstallGate(root)) { InstallStopped(); }
        }
        private void InstallStopped()
        {
            package.VerifyPayload(); Native();
            if (Pending() != null) throw new InvalidOperationException("미완료 설치/복원 journal이 있습니다. '복원'으로 이전 상태를 먼저 복구하세요: " + journalPath);
            log(gameFiles.Count==package.Data.files.Count?"공식 런처 한국어화 포함":"배포판 런처 원본 보존. 보정기를 먼저 켜고 원래 게임 실행 경로를 사용하세요.");
            InstallState old = State(); InstallPlan(old); // Read-only preflight before even creating the lock.
            using (FileStream gate = Lock())
            {
                Native();
                if (Pending() != null) throw new InvalidOperationException("다른 작업의 미완료 journal이 생겼습니다. 복원이 필요합니다.");
                old = State(); List<PlannedFile> list = InstallPlan(old);
                if (old != null && old.installed && list.All(x => Matches(x.Destination, true, x.AfterHash)))
                { log("이미 같은 패키지가 설치되어 있습니다. 원본 백업을 유지했습니다."); return; }
                Transact("Install", list, old);
            }
        }
        private List<PlannedFile> RestorePlan(InstallState state)
        {
            List<PlannedFile> list = new List<PlannedFile>(); List<string> bad = new List<string>();
            foreach (StateEntry e in state.files)
            {
                string path = Destination(e.kind, e.path);
                string current = File.Exists(Program.Io(path)) ? Program.Hash(path) : null;
                if (!Matches(path, true, e.target_sha256) && !IsKnownRewardTriple(e.kind, e.path, current)) bad.Add(e.kind + "/" + e.path + " (현재 패치 해시와 다름)");
                list.Add(new PlannedFile { Kind = e.kind, Relative = e.path, Destination = path,
                    Source = e.original_exists ? Backup(e.original_backup) : null,
                    BeforeExists = true, BeforeHash = current,
                    AfterExists = e.original_exists, AfterHash = e.original_sha256, Original = e });
            }
            Failures(bad, "복원 전 전체 검사 실패:", Path.Combine(owned, "Backups"));
            return list;
        }
        internal void Restore()
        {
            using (RuntimeInstallGate runtime = new RuntimeInstallGate(root)) { RestoreStopped(); }
        }
        private void RestoreStopped()
        {
            Native(); Journal pending = Pending();
            if (pending != null)
            {
                CheckRecovery(pending); // No writes until all recovery inputs are verified.
                using (FileStream gate = Lock())
                {
                    Native();
                    pending = Pending();
                    if (pending != null) { CheckRecovery(pending); Rollback(pending); log("미완료 트랜잭션의 이전 상태를 복구했습니다."); }
                }
            }
            InstallState state = State();
            if (state == null || !state.installed)
            {
                if (state != null) using (FileStream gate = Lock()) { Native(); RetireRestoredMetadata(State()); }
                log("설치 상태가 없습니다. 게임 파일을 변경하지 않았습니다."); return;
            }
            RestorePlan(state);
            using (FileStream gate = Lock())
            {
                Native();
                if (Pending() != null) throw new InvalidOperationException("다른 미완료 트랜잭션이 있습니다. 다시 복원해 주세요.");
                state = State(); if (state == null || !state.installed) return;
                Transact("Restore", RestorePlan(state), state);
                RetireRestoredMetadata(State());
            }
        }
        // Fully restored state/journal are archived after all file checks, allowing a different package (including the old base installer).
        private void RetireRestoredMetadata(InstallState state)
        {
            if (state == null) return;
            if (state.installed || Pending() != null) throw new InvalidOperationException("복원 완료 상태가 아니므로 메타데이터를 보존합니다.");
            foreach (StateEntry e in state.files)
                if (!Matches(Destination(e.kind, e.path), e.original_exists, e.original_sha256))
                    throw new InvalidOperationException("원본 복원 검증 실패, 메타데이터를 보존합니다: " + e.path);
            string id = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string prefix = "Backups\\" + id + "\\";
            string stateHash = Program.Hash(statePath);
            Program.VerifiedCopy(statePath, Backup(prefix + "retired-state.json"), stateHash);
            if (File.Exists(Program.Io(journalPath)))
            {
                string journalHash = Program.Hash(journalPath);
                Program.VerifiedCopy(journalPath, Backup(prefix + "retired-journal.json"), journalHash);
                if (!Program.Eq(Program.Hash(journalPath), journalHash)) throw new IOException("기록이 정리 중 변경되었습니다.");
                File.Delete(Program.Io(journalPath));
            }
            if (!Program.Eq(Program.Hash(statePath), stateHash)) throw new IOException("복원 상태가 정리 중 변경되었습니다.");
            File.Delete(Program.Io(statePath));
            log("복원 완료 상태와 journal을 백업 보존했습니다. 다른 패키지를 설치할 수 있습니다.");
        }
        private void SaveJournal(Journal j)
        {
            byte[] b = Program.Serialize(j);
            Program.AtomicBytes(owned, Backup("Backups\\" + j.transaction + "\\transaction.json"), b);
            Program.AtomicBytes(owned, journalPath, b);
        }
        private void Transact(string operation, List<PlannedFile> list, InstallState old)
        {
            string id = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string prefix = "Backups\\" + id + "\\";
            Journal j = new Journal { transaction = id, operation = operation, status = "Prepared", game_root = root,
                manifest_sha256 = package.ManifestHash, previous_state_exists = File.Exists(Program.Io(statePath)) };
            InstallState next = new InstallState { installed = operation == "Install", game_root = root,
                native_exe_sha256 = package.Data.native_exe_sha256, manifest_sha256 = package.ManifestHash,
                updated_utc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) };
            // Stage every current/original file and every output before a game-file write.
            foreach (PlannedFile p in list)
            {
                if (!Matches(p.Destination, p.BeforeExists, p.BeforeHash)) throw new IOException("준비 중 파일이 바뀌었습니다: " + p.Relative);
                ActionEntry a = new ActionEntry { kind = p.Kind, path = p.Relative, before_exists = p.BeforeExists,
                    before_sha256 = p.BeforeHash, after_exists = p.AfterExists, after_sha256 = p.AfterHash };
                if (p.BeforeExists)
                {
                    a.before_backup = prefix + "before\\" + p.Kind + "\\" + p.Relative;
                    Program.VerifiedCopy(p.Destination, Backup(a.before_backup), p.BeforeHash);
                }
                if (p.AfterExists)
                {
                    a.after_staged = prefix + "after\\" + p.Kind + "\\" + p.Relative;
                    Program.VerifiedCopy(p.Source, Backup(a.after_staged), p.AfterHash);
                }
                j.files.Add(a);
                StateEntry original = p.Original ?? new StateEntry { kind = p.Kind, path = p.Relative,
                    original_exists = p.BeforeExists, original_sha256 = p.BeforeHash, original_backup = a.before_backup,
                    target_sha256 = p.AfterHash, target_size = package.Entry(p.Kind, p.Relative).target_size };
                next.files.Add(original);
            }
            if (j.previous_state_exists)
            {
                j.previous_state_backup = prefix + "previous-state.json"; j.previous_state_sha256 = Program.Hash(statePath);
                Program.VerifiedCopy(statePath, Backup(j.previous_state_backup), j.previous_state_sha256);
            }
            byte[] stateBytes = Program.Serialize(next);
            j.proposed_state_backup = prefix + "proposed-state.json"; j.proposed_state_sha256 = Program.BytesHash(stateBytes);
            Program.AtomicBytes(owned, Backup(j.proposed_state_backup), stateBytes);
            EnsureGameStopped(root);
            SaveJournal(j);
            log(operation + " 트랜잭션 백업: " + Backup(prefix + "transaction.json"));
            try
            {
                j.status = "Applying"; SaveJournal(j);
                EnsureGameStopped(root);
                foreach (ActionEntry a in j.files)
                {
                    string path = Destination(a.kind, a.path);
                    if (!Matches(path, a.before_exists, a.before_sha256)) throw new IOException("적용 직전 파일이 바뀌었습니다: " + a.path);
                    if (a.after_exists) Program.AtomicCopy(root, Backup(a.after_staged), path, a.after_sha256);
                    else if (File.Exists(Program.Io(path))) File.Delete(Program.Io(path)); // Only a verified installed file whose recorded original was absent.
                    if (!Matches(path, a.after_exists, a.after_sha256)) throw new IOException("적용 후 검증 실패: " + a.path);
                    log(operation + ": " + a.kind + "/" + a.path);
                }
                foreach (ActionEntry a in j.files)
                    if (!Matches(Destination(a.kind, a.path), a.after_exists, a.after_sha256)) throw new IOException("최종 파일 해시 검증 실패: " + a.path);
                Program.AtomicBytes(owned, statePath, stateBytes);
                if (!Program.Eq(Program.Hash(statePath), j.proposed_state_sha256)) throw new IOException("설치 상태 저장 검증 실패");
                j.status = "Committed"; SaveJournal(j);
                log(operation == "Install" ? "설치 완료. 전체 payload/support 해시를 확인했습니다." : "복원 완료. 백업 원본의 해시를 확인했습니다. 백업은 보존했습니다.");
            }
            catch (Exception ex)
            {
                log("작업 실패, 이전 상태로 롤백합니다: " + ex.Message);
                try { Rollback(j); }
                catch (Exception rollback) { throw new IOException("작업 실패: " + ex.Message + "\r\n롤백도 완결되지 않았습니다: " + rollback.Message + "\r\n백업/journal을 보존했습니다: " + owned, ex); }
                throw new IOException("작업 실패 후 이전 상태로 롤백했습니다: " + ex.Message + "\r\n백업: " + owned, ex);
            }
        }
        private void CheckRecovery(Journal j)
        {
            List<string> bad = new List<string>();
            foreach (ActionEntry a in j.files)
            {
                string path = Destination(a.kind, a.path);
                if (!Matches(path, a.before_exists, a.before_sha256) && !Matches(path, a.after_exists, a.after_sha256)) bad.Add(a.path + " (트랜잭션 전/후 어느 해시와도 다름)");
                if (a.before_exists && !Matches(Backup(a.before_backup), true, a.before_sha256)) bad.Add(a.path + " (롤백 백업 손상)");
            }
            CheckStateRecovery(j, bad);
            Failures(bad, "미완료 트랜잭션 복구 전 검사 실패:", owned);
        }
        private void CheckStateRecovery(Journal j, List<string> bad)
        {
            if (j.previous_state_exists && !Matches(Backup(j.previous_state_backup), true, j.previous_state_sha256)) bad.Add("이전 설치 상태 백업 손상");
            if (!Matches(statePath, j.previous_state_exists, j.previous_state_sha256) && !Matches(statePath, true, j.proposed_state_sha256)) bad.Add("설치 상태 파일이 트랜잭션 전/후 어느 해시와도 다름");
        }
        private void Rollback(Journal j)
        {
            j.status = "RollingBack";
            try { SaveJournal(j); } catch (Exception ex) { log("journal 갱신 실패, 기존 복구 기록을 보존합니다: " + ex.Message); }
            List<string> bad = new List<string>();
            foreach (ActionEntry a in j.files.AsEnumerable().Reverse())
            {
                try
                {
                    string path = Destination(a.kind, a.path);
                    if (Matches(path, a.before_exists, a.before_sha256)) continue;
                    if (!Matches(path, a.after_exists, a.after_sha256)) throw new IOException("외부 변경 파일을 덮어쓰지 않음");
                    if (a.before_exists)
                    {
                        if (!Matches(Backup(a.before_backup), true, a.before_sha256)) throw new IOException("백업 해시 불일치");
                        Program.AtomicCopy(root, Backup(a.before_backup), path, a.before_sha256);
                    }
                    else if (File.Exists(Program.Io(path))) File.Delete(Program.Io(path));
                    if (!Matches(path, a.before_exists, a.before_sha256)) throw new IOException("롤백 후 해시 불일치");
                }
                catch (Exception ex) { bad.Add(a.kind + "/" + a.path + ": " + ex.Message); }
            }
            if (bad.Count == 0)
            {
                CheckStateRecovery(j, bad);
                if (bad.Count == 0)
                {
                    if (j.previous_state_exists) Program.AtomicCopy(owned, Backup(j.previous_state_backup), statePath, j.previous_state_sha256);
                    else if (File.Exists(Program.Io(statePath))) File.Delete(Program.Io(statePath));
                }
            }
            j.errors = bad; j.status = bad.Count == 0 ? "RolledBack" : "RollbackFailed";
            SaveJournal(j);
            if (bad.Count != 0) throw new IOException(String.Join("\r\n", bad));
        }
    }

    internal sealed class InstallerForm : Form
    {
        private readonly TextBox path = new TextBox { Width = 540 };
        private readonly TextBox output = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private readonly Button browse = new Button { Text = "게임 실행파일 선택", AutoSize = true };
        private readonly Button install = new Button { Text = "설치", AutoSize = true };
        private readonly Button restore = new Button { Text = "복원", AutoSize = true };
        private readonly Button check = new Button { Text = "호환성 검사", AutoSize = true };
        private bool busy;
        internal InstallerForm()
        {
            Text = "FFVII 2026 Steam/GOG 통합 한글패치"; Width = 850; Height = 550; MinimumSize = new Size(760, 440);
            StartPosition = FormStartPosition.CenterScreen; Font = new Font("맑은 고딕", 10);
            TableLayoutPanel panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new Padding(14) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.Controls.Add(new Label { AutoSize = true, Text = "FFVII 2026 Steam/GOG x64 지원 빌드\r\nSteam 설치 폴더를 먼저 찾고, 없으면 직접 고릅니다(경로 입력 또는 실행파일 선택).\r\n실행파일로 Steam/GOG판을 자동 구분합니다." });
            FlowLayoutPanel pick = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true }; pick.Controls.Add(path); pick.Controls.Add(browse); panel.Controls.Add(pick);
            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true }; actions.Controls.Add(check); actions.Controls.Add(install); actions.Controls.Add(restore); panel.Controls.Add(actions); panel.Controls.Add(output); Controls.Add(panel);
            browse.Click += delegate
            {
                using (OpenFileDialog dialog = new OpenFileDialog { Title = "FFVII 2026 공식 실행파일 선택", Filter = "FFVII 실행파일|FFVII.exe;FFVII_LAUNCHER.exe", CheckFileExists = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string name = Path.GetFileName(dialog.FileName);
                    if (!Program.Eq(name, "FFVII.exe") && !Program.Eq(name, "FFVII_LAUNCHER.exe"))
                    { MessageBox.Show(this, "FFVII.exe 또는 공식 FFVII_LAUNCHER.exe를 선택하세요."); return; }
                    path.Text = Program.Full(Path.GetDirectoryName(dialog.FileName));
                }
            };
            check.Click += delegate { CheckCompatibility(); };
            install.Click += delegate { Run(true); }; restore.Click += delegate { Run(false); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) { e.Cancel = true; Log("트랜잭션 완료/롤백을 기다려 주세요."); } };
            string found = Compatibility.FindSteamGame();
            if (found.Length != 0) { path.Text = found; Log("Steam 설치 폴더를 자동으로 찾았습니다: " + found); }
            else Log("Steam 설치 폴더를 찾지 못했습니다. '게임 실행파일 선택'을 누르거나 게임 폴더 경로를 직접 입력하세요.");
        }
        private void Log(string message)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), message); return; }
            output.AppendText(message + Environment.NewLine);
        }
        private void CheckCompatibility() {
            string selected;
            try {selected=Compatibility.SelectRoot(path.Text);}catch(Exception ex){MessageBox.Show(this,ex.Message);return;}
            busy=true;check.Enabled=browse.Enabled=install.Enabled=restore.Enabled=false;
            Task.Factory.StartNew(delegate {
                try {
                    var report=BuildProfile.Inspect(AppDomain.CurrentDomain.BaseDirectory,selected);string text=Program.Json.Serialize(report);Log(text);
                    BeginInvoke(new Action(delegate {
                        MessageBox.Show(this,(bool)report["can_install"]?"실행파일과 대상 데이터 및 경로 조건이 일치합니다. 기존 패치 설치 상태는 별도로 확인합니다.":report.ContainsKey("requires_previous_restore")&&(bool)report["requires_previous_restore"]?"기존 패치는 해당 버전 설치기로 먼저 복원하세요.":report.ContainsKey("managed_launcher_path_safe")&&!(bool)report["managed_launcher_path_safe"]?"게임 설치 경로가 너무 깊습니다. 게임을 짧은 경로로 옮겨 주세요. 파일은 변경하지 않았습니다.":"지원 실행파일 또는 데이터가 다릅니다. 아래 JSON 검사 결과를 전달해 주세요.","읽기 전용 호환성 검사");
                        using(var dialog=new SaveFileDialog {Filter="JSON 검사 결과|*.json",FileName="FF7_compatibility.json"})
                            if(dialog.ShowDialog(this)==DialogResult.OK)File.WriteAllText(dialog.FileName,text,System.Text.Encoding.UTF8);
                    }));
                }catch(Exception ex){Log(ex.Message);BeginInvoke(new Action(delegate{MessageBox.Show(this,ex.Message,"호환성 검사 오류");}));}
                finally {BeginInvoke(new Action(delegate{busy=false;check.Enabled=browse.Enabled=install.Enabled=restore.Enabled=true;}));}
            });
        }
        private void Run(bool apply)
        {
            if (String.IsNullOrEmpty(path.Text)) { MessageBox.Show(this, "먼저 게임 실행파일을 선택하세요."); return; }
            string selected;try{selected=Compatibility.SelectRoot(path.Text);}catch(Exception ex){MessageBox.Show(this,ex.Message);return;}
            busy = true; check.Enabled = browse.Enabled = install.Enabled = restore.Enabled = false;
            Task.Factory.StartNew(delegate
            {
                try
                {
                    Engine engine = new Engine(BuildProfile.Select(AppDomain.CurrentDomain.BaseDirectory,selected), selected, Log);
                    if (apply) engine.Install(); else engine.Restore();
                    BeginInvoke(new Action(delegate { MessageBox.Show(this, apply ? "설치 검증을 완료했습니다. 로그를 확인하세요." : "복원 작업을 완료했습니다. 로그를 확인하세요.", "완료"); }));
                }
                catch (Exception ex)
                {
                    Log("중단: " + ex.Message);
                    BeginInvoke(new Action(delegate { MessageBox.Show(this, ex.Message, "파일을 보호하기 위해 중단", MessageBoxButtons.OK, MessageBoxIcon.Error); }));
                }
                finally { BeginInvoke(new Action(delegate { busy = false; check.Enabled = browse.Enabled = install.Enabled = restore.Enabled = true; })); }
            });
        }
    }
}
