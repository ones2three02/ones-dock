using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using LucDockApp;

public static class UnitSmoke
{
    private static int _passed;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TestWlanInterfaceInfo
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public int isState;
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception("ASSERTION FAILED: " + msg);
        _passed++;
    }

    public static int Main(string[] args)
    {
        string exePath = (args != null && args.Length > 0) ? args[0] : Path.GetFullPath("LucDock.exe");
        Assembly asm = Assembly.LoadFrom(exePath);

        // 1. BUG 05: MinimizeStartupWindows defaults to false
        DockPrefs defPrefs = DockPrefs.CreateDefault();
        Assert(defPrefs != null && !defPrefs.MinimizeStartupWindows, "DockPrefs.CreateDefault().MinimizeStartupWindows must be false");

        // 2. BUG 01: Program.IsSafeEventName validation
        Type progType = asm.GetType("LucDockApp.Program", true);
        MethodInfo isSafeEv = progType.GetMethod("IsSafeEventName", BindingFlags.Static | BindingFlags.NonPublic);
        Assert(isSafeEv != null, "Program.IsSafeEventName method exists");
        Assert((bool)isSafeEv.Invoke(null, new object[] { "LucDock_PatchReady_0123456789abcdef" }), "Valid ready event accepted");
        Assert(!(bool)isSafeEv.Invoke(null, new object[] { "" }), "Empty ready event rejected");
        Assert(!(bool)isSafeEv.Invoke(null, new object[] { "bad/name" }), "Slash in ready event rejected");
        Assert(!(bool)isSafeEv.Invoke(null, new object[] { new string('a', 65) }), "Overlong ready event rejected");

        // 3. Issue 6: WeatherService.BuildKey separates __AUTO__, __UNSET__, and manual cities
        Type weatherType = asm.GetType("LucDockApp.WeatherService", true);
        MethodInfo buildKey = weatherType.GetMethod("BuildKey", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo getCached = weatherType.GetMethod("GetCached", BindingFlags.Static | BindingFlags.Public);
        Assert(buildKey != null && getCached != null, "WeatherService methods exist");
        string kAuto = (string)buildKey.Invoke(null, new object[] { true, "" });
        string kUnset = (string)buildKey.Invoke(null, new object[] { false, "" });
        string kCity = (string)buildKey.Invoke(null, new object[] { false, " Shanghai " });
        Assert(kAuto.StartsWith("__AUTO__|"), "Auto weather key starts with __AUTO__|");
        Assert(kUnset.StartsWith("__UNSET__|"), "Manual-empty weather key starts with __UNSET__|");
        Assert(kAuto != kUnset, "Auto and manual-empty weather keys must not collide");
        Assert(kCity.StartsWith("city:shanghai|"), "Manual city weather key normalized");
        Assert(getCached.Invoke(null, new object[] { false, "" }) == null, "Manual-empty weather never returns cache");

        // 4. Issue 7: LyricsEngine.EnsureChineseTranslation aborts immediately when switch is off
        Type lrcType = asm.GetType("LucDockApp.LyricsEngine", true);
        MethodInfo ensureTrans = lrcType.GetMethod("EnsureChineseTranslation", new[] { typeof(SongLyrics), typeof(Func<bool>) });
        Assert(ensureTrans != null, "LyricsEngine.EnsureChineseTranslation(SongLyrics, Func<bool>) exists");
        var sampleLrc = new SongLyrics
        {
            HasTrans = false,
            Lines = new List<LyricLine>
            {
                new LyricLine { TimeSec = 1.0, Text = "Hello world from LucDock test" },
                new LyricLine { TimeSec = 4.0, Text = "Another English lyric line" }
            }
        };
        Func<bool> alwaysOff = () => false;
        bool transOk = (bool)ensureTrans.Invoke(null, new object[] { sampleLrc, alwaysOff });
        Assert(!transOk, "EnsureChineseTranslation returns false when shouldContinue() is false");
        Assert(!sampleLrc.HasTrans, "SongLyrics.HasTrans remains false when aborted");

        // 5. Issue 8: NetworkWifiHelper.ResolveTargetInterface strictly respects explicit GUID
        Type wifiType = asm.GetType("LucDockApp.NetworkWifiHelper", true);
        MethodInfo resolveIface = wifiType.GetMethod("ResolveTargetInterface", BindingFlags.Static | BindingFlags.NonPublic);
        Assert(resolveIface != null, "NetworkWifiHelper.ResolveTargetInterface exists");
        Guid g1 = Guid.NewGuid();
        Guid g2 = Guid.NewGuid();
        Guid missing = Guid.NewGuid();
        int itemSize = Marshal.SizeOf(typeof(TestWlanInterfaceInfo));
        IntPtr buf = Marshal.AllocHGlobal(8 + itemSize * 2);
        try
        {
            Marshal.WriteInt32(buf, 0, 2);
            Marshal.WriteInt32(buf, 4, 0);
            var info1 = new TestWlanInterfaceInfo { InterfaceGuid = g1, strInterfaceDescription = "Adapter1", isState = 0 };
            var info2 = new TestWlanInterfaceInfo { InterfaceGuid = g2, strInterfaceDescription = "Adapter2", isState = 1 };
            Marshal.StructureToPtr(info1, new IntPtr(buf.ToInt64() + 8), false);
            Marshal.StructureToPtr(info2, new IntPtr(buf.ToInt64() + 8 + itemSize), false);

            Guid rExact = (Guid)resolveIface.Invoke(null, new object[] { buf, g1 });
            Guid rMissing = (Guid)resolveIface.Invoke(null, new object[] { buf, missing });
            Guid rAuto = (Guid)resolveIface.Invoke(null, new object[] { buf, Guid.Empty });
            Assert(rExact == g1, "Explicit existing adapter GUID resolves to itself");
            Assert(rMissing == Guid.Empty, "Explicit missing adapter GUID must return Guid.Empty (never another adapter)");
            Assert(rAuto == g2, "Unspecified adapter GUID prefers connected adapter");
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        // 6. TodoStore: corrupt file backup preservation + unique-ID mutation
        string tmpDir = Path.Combine(Path.GetTempPath(), "LucDock_UnitSmoke_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string corruptTodo = Path.Combine(tmpDir, "todos.json");
            string corruptPayload = "[{\"Text\":\"broken json";
            File.WriteAllText(corruptTodo, corruptPayload, Encoding.UTF8);

            Type todoType = asm.GetType("LucDockApp.TodoStore", true);
            MethodInfo getSnap = todoType.GetMethod("GetSnapshot", BindingFlags.Static | BindingFlags.Public);
            MethodInfo mutate = todoType.GetMethod("Mutate", BindingFlags.Static | BindingFlags.Public);
            Assert(getSnap != null && mutate != null, "TodoStore methods exist");

            var snap = (List<TodoItem>)getSnap.Invoke(null, new object[] { corruptTodo, true });
            Assert(snap != null && snap.Count >= 1, "TodoStore falls back cleanly on corrupt json");
            string[] baks = Directory.GetFiles(tmpDir, "todos.json.corrupt.*.bak");
            Assert(baks.Length == 1, "Corrupt todos.json is backed up before fallback");
            Assert(File.ReadAllText(baks[0], Encoding.UTF8) == corruptPayload, "Corrupt backup preserves exact original bytes");

            string cleanTodo = Path.Combine(tmpDir, "todos_clean.json");
            Action<List<TodoItem>> addTwo = list =>
            {
                list.Clear();
                list.Add(new TodoItem { Id = "id-a", Text = "Same Name", Done = false });
                list.Add(new TodoItem { Id = "id-b", Text = "Same Name", Done = false });
            };
            Assert((bool)mutate.Invoke(null, new object[] { cleanTodo, false, addTwo }), "TodoStore.Mutate seeds two same-name items");
            Action<List<TodoItem>> toggleSecond = list =>
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Id == "id-b") list[i].Done = true;
            };
            Assert((bool)mutate.Invoke(null, new object[] { cleanTodo, false, toggleSecond }), "TodoStore.Mutate updates only id-b");
            var after = (List<TodoItem>)getSnap.Invoke(null, new object[] { cleanTodo, false });
            Assert(after.Count == 2 && !after[0].Done && after[1].Done, "Unique ID mutation keeps first same-name item untouched");
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        Console.WriteLine("UnitSmoke PASSED (" + _passed + " assertions).");
        return 0;
    }
}
