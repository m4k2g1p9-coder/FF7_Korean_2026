// KoreanLauncher.exe wrapper: runs the original Korean launcher (embedded resource "KoreanLauncher.Core")
// unchanged in this process, and adds the field/world-map 1.5x patch for speed state 2 (2X).
// Field patch: FFVII.exe+0x4B439 (shared clock multiplier). State 2 and game mode 2 (field) or 4 (world map)
// -> clock x1.5 (odd remainder carried). Everything else unchanged: off x1, 3X x3, 2X in battle x2.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("KoreanLauncher")]
[assembly: AssemblyProduct("FINAL FANTASY VII 2026 Korean Patch")]

internal static class Entry
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || !args[0].StartsWith("--", StringComparison.Ordinal))
            FieldSpeed.Start();
        byte[] core;
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("KoreanLauncher.Core"))
        {
            core = new byte[s.Length];
            int read = 0;
            while (read < core.Length) read += s.Read(core, read, core.Length - read);
        }
        MethodInfo main = Assembly.Load(core).EntryPoint;
        try
        {
            object r = main.Invoke(null, new object[] { args });
            return r is int ? (int)r : 0;
        }
        catch (TargetInvocationException e)
        {
            if (e.InnerException != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}

internal static class FieldSpeed
{
    // generated from field15w_patch.json
    private const long ImageSize = /*IMAGE_SIZE*/0;
    private const int SiteRva = /*SITE_RVA*/0;
    private static readonly byte[] Expected = Hex("/*EXPECTED*/");
    private static readonly byte[] CaveCode = Hex("/*CODE_HEX*/");
    // relocs: offset, next_offset, target (>=0 game RVA, -1 = cave data page)
    private static readonly int[,] Relocs = /*RELOCS*/null;
    private static readonly int[] AnchorRva = /*ANCHOR_RVA*/null;
    private static readonly byte[][] AnchorBytes = /*ANCHOR_BYTES*/null;

    private const int Page = 0x1000, CaveSize = 0x2000, HeaderOffset = 0xF00;
    private static readonly byte[] Signature = Encoding.ASCII.GetBytes("FF7KO-FIELD15-v1\0");
    private static readonly HashSet<int> done = new HashSet<int>();
    private static readonly Dictionary<int, DateTime> firstSeen = new Dictionary<int, DateTime>();
    private static Mutex single;
    private static string logPath;

    public static void Start()
    {
        try
        {
            string home = AppDomain.CurrentDomain.BaseDirectory;
            logPath = Path.Combine(home, "field_speed.log");
            if (File.Exists(Path.Combine(home, "FieldSpeed.disabled"))) { Log("disabled by FieldSpeed.disabled"); return; }
            bool created;
            single = new Mutex(false, "Local\\FF7Korean2026FieldSpeed", out created);
            if (!single.WaitOne(0)) return; // another launcher instance already watches
            Thread t = new Thread(Loop) { IsBackground = true, Name = "FieldSpeed", Priority = ThreadPriority.BelowNormal };
            t.Start();
        }
        catch (Exception e) { Log("start failed: " + e.Message); }
    }

    private static void Loop()
    {
        Log("watcher ready (2X: field/world map x1.5, battle x2)");
        while (true)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("FFVII"))
                {
                    using (p)
                    {
                        if (done.Contains(p.Id)) continue;
                        if (!firstSeen.ContainsKey(p.Id)) firstSeen[p.Id] = DateTime.UtcNow;
                        string result = TryPatch(p.Id);
                        if (result == null) continue; // code not decrypted yet, retry
                        done.Add(p.Id);
                        Log("pid=" + p.Id + " " + result);
                    }
                }
                foreach (int pid in new List<int>(firstSeen.Keys))
                    if (!done.Contains(pid) && DateTime.UtcNow - firstSeen[pid] > TimeSpan.FromMinutes(10))
                    { done.Add(pid); Log("pid=" + pid + " gave up: expected bytes never appeared"); }
            }
            catch (Exception e) { Log("loop error: " + e.Message); }
            Thread.Sleep(700);
        }
    }

    // returns null to retry later, otherwise a final status line
    private static string TryPatch(int pid)
    {
        IntPtr h = OpenProcess(0x0438, false, pid); // VM_OPERATION|VM_READ|VM_WRITE|QUERY_INFORMATION
        if (h == IntPtr.Zero) return null;
        try
        {
            long baseAddr, size;
            if (!MainModule(h, out baseAddr, out size)) return null;
            // Steam (DRM) and GOG builds may differ in image size; the byte checks below decide support.
            if (size < SiteRva + 0x1000 || size > ImageSize * 2) return "skipped: unsupported FFVII.exe (image size 0x" + size.ToString("X") + ")";
            byte[] cur = Read(h, baseAddr + SiteRva, Expected.Length);
            if (cur == null) return null;
            if (cur[0] == 0xE9)
            {
                long cave = baseAddr + SiteRva + 5 + BitConverter.ToInt32(cur, 1);
                byte[] sig = Read(h, cave + HeaderOffset, Signature.Length);
                return sig != null && Same(sig, Signature) ? "already patched" : null;
            }
            if (!Same(cur, Expected)) return null;
            for (int i = 0; i < AnchorRva.Length; i++)
            {
                byte[] a = Read(h, baseAddr + AnchorRva[i], AnchorBytes[i].Length);
                if (a == null || !Same(a, AnchorBytes[i])) return null;
            }
            return Apply(h, pid, baseAddr);
        }
        finally { CloseHandle(h); }
    }

    private static string Apply(IntPtr h, int pid, long baseAddr)
    {
        long site = baseAddr + SiteRva;
        long cave = AllocateNear(h, site);
        if (cave == 0) return "failed: no memory near module";
        byte[] code = (byte[])CaveCode.Clone();
        for (int i = 0; i < Relocs.GetLength(0); i++)
        {
            long target = Relocs[i, 2] >= 0 ? baseAddr + Relocs[i, 2] : cave + Page;
            long disp = target - (cave + Relocs[i, 1]);
            if (disp < int.MinValue || disp > int.MaxValue) { VirtualFreeEx(h, (IntPtr)cave, UIntPtr.Zero, 0x8000); return "failed: reloc out of range"; }
            Array.Copy(BitConverter.GetBytes((int)disp), 0, code, Relocs[i, 0], 4);
        }
        uint old;
        if (!Write(h, cave, code) || !Write(h, cave + HeaderOffset, Signature)
            || !VirtualProtectEx(h, (IntPtr)cave, (UIntPtr)Page, 0x20, out old))
        { VirtualFreeEx(h, (IntPtr)cave, UIntPtr.Zero, 0x8000); return "failed: cave write"; }
        FlushInstructionCache(h, (IntPtr)cave, (UIntPtr)code.Length);

        byte[] patch = new byte[Expected.Length];
        for (int i = 0; i < patch.Length; i++) patch[i] = 0x90;
        patch[0] = 0xE9;
        Array.Copy(BitConverter.GetBytes((int)(cave - (site + 5))), 0, patch, 1, 4);

        for (int attempt = 0; attempt < 30; attempt++)
        {
            List<IntPtr> threads = SuspendAll(pid);
            try
            {
                if (threads == null) continue;
                bool busy = false;
                foreach (IntPtr t in threads)
                {
                    long rip = Rip(t);
                    if (rip >= site && rip < site + patch.Length) { busy = true; break; }
                }
                if (busy) continue;
                byte[] cur = Read(h, site, Expected.Length);
                if (cur == null || !Same(cur, Expected)) { VirtualFreeEx(h, (IntPtr)cave, UIntPtr.Zero, 0x8000); return "failed: site changed"; }
                if (!VirtualProtectEx(h, (IntPtr)site, (UIntPtr)patch.Length, 0x40, out old)) break;
                bool ok = Write(h, site, patch);
                uint ignored;
                VirtualProtectEx(h, (IntPtr)site, (UIntPtr)patch.Length, old, out ignored);
                FlushInstructionCache(h, (IntPtr)site, (UIntPtr)patch.Length);
                byte[] check = Read(h, site, patch.Length);
                if (ok && check != null && Same(check, patch)) return "patched (cave 0x" + cave.ToString("X") + ")";
                if (check != null && Same(check, Expected)) break;
                return "failed: partial write";
            }
            finally { ResumeAll(threads); Thread.Sleep(5); }
        }
        VirtualFreeEx(h, (IntPtr)cave, UIntPtr.Zero, 0x8000);
        return "failed: could not write hook";
    }

    private static long AllocateNear(IntPtr h, long site)
    {
        const long gran = 0x10000, limit = 0x60000000;
        long start = site & ~(gran - 1);
        for (long d = gran * 16; d < limit; d += gran)
        {
            foreach (long addr in new[] { start - d, start + 0x2200000 + d })
            {
                if (addr <= 0) continue;
                IntPtr p = VirtualAllocEx(h, (IntPtr)addr, (UIntPtr)CaveSize, 0x3000, 0x04);
                if (p != IntPtr.Zero) return p.ToInt64();
            }
        }
        return 0;
    }

    private static List<IntPtr> SuspendAll(int pid)
    {
        List<IntPtr> list = new List<IntPtr>();
        IntPtr snap = CreateToolhelp32Snapshot(0x4, 0);
        if (snap == (IntPtr)(-1)) return null;
        try
        {
            THREADENTRY32 te = new THREADENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(THREADENTRY32)) };
            for (bool more = Thread32First(snap, ref te); more; more = Thread32Next(snap, ref te))
            {
                if (te.th32OwnerProcessID != pid) continue;
                IntPtr t = OpenThread(0x000A, false, te.th32ThreadID); // SUSPEND_RESUME|GET_CONTEXT
                if (t == IntPtr.Zero) continue;
                if (SuspendThread(t) == uint.MaxValue) { CloseHandle(t); continue; }
                list.Add(t);
            }
        }
        finally { CloseHandle(snap); }
        return list;
    }

    private static void ResumeAll(List<IntPtr> threads)
    {
        if (threads == null) return;
        foreach (IntPtr t in threads) { ResumeThread(t); CloseHandle(t); }
    }

    private static long Rip(IntPtr thread)
    {
        IntPtr raw = Marshal.AllocHGlobal(1232 + 16);
        try
        {
            IntPtr ctx = (IntPtr)((raw.ToInt64() + 15) & ~15L);
            for (int i = 0; i < 1232; i += 8) Marshal.WriteInt64(ctx, i, 0);
            Marshal.WriteInt32(ctx, 0x30, 0x100001); // CONTEXT_AMD64 | CONTROL
            if (!GetThreadContext(thread, ctx)) return -1;
            return Marshal.ReadInt64(ctx, 0xF8);
        }
        finally { Marshal.FreeHGlobal(raw); }
    }

    private static bool MainModule(IntPtr h, out long baseAddr, out long size)
    {
        baseAddr = size = 0;
        IntPtr[] mods = new IntPtr[1];
        uint needed;
        if (!EnumProcessModulesEx(h, mods, (uint)IntPtr.Size, out needed, 0x3) || mods[0] == IntPtr.Zero) return false;
        MODULEINFO mi;
        if (!GetModuleInformation(h, mods[0], out mi, (uint)Marshal.SizeOf(typeof(MODULEINFO)))) return false;
        baseAddr = mi.lpBaseOfDll.ToInt64(); size = mi.SizeOfImage;
        return true;
    }

    private static byte[] Read(IntPtr h, long addr, int n)
    {
        byte[] b = new byte[n]; IntPtr got;
        return ReadProcessMemory(h, (IntPtr)addr, b, (IntPtr)n, out got) && got.ToInt64() == n ? b : null;
    }

    private static bool Write(IntPtr h, long addr, byte[] b)
    {
        IntPtr put;
        return WriteProcessMemory(h, (IntPtr)addr, b, (IntPtr)b.Length, out put) && put.ToInt64() == b.Length;
    }

    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static byte[] Hex(string s)
    {
        byte[] b = new byte[s.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
        return b;
    }

    private static void Log(string line)
    {
        try { if (logPath != null) File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") + " " + line + "\r\n", Encoding.UTF8); }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)] private struct MODULEINFO { public IntPtr lpBaseOfDll; public uint SizeOfImage; public IntPtr EntryPoint; }
    [StructLayout(LayoutKind.Sequential)] private struct THREADENTRY32 { public uint dwSize, cntUsage, th32ThreadID, th32OwnerProcessID; public int tpBasePri, tpDeltaPri; public uint dwFlags; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, UIntPtr size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, UIntPtr size, uint protect, out uint old);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool Thread32First(IntPtr snap, ref THREADENTRY32 te);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool Thread32Next(IntPtr snap, ref THREADENTRY32 te);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint SuspendThread(IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetThreadContext(IntPtr t, IntPtr ctx);
    [DllImport("psapi.dll", SetLastError = true)] private static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] mods, uint cb, out uint needed, uint filter);
    [DllImport("psapi.dll", SetLastError = true)] private static extern bool GetModuleInformation(IntPtr h, IntPtr mod, out MODULEINFO info, uint cb);
}
