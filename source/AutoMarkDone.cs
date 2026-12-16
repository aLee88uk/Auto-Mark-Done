﻿using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using RDR2;
using RDR2.Math;

// Auto Tracker (AutoMarkDone) - companion extension for "All Map Markers" (RDR2).
// Marks map pins as DONE automatically:
//   1) when you stand still next to a pin, or
//   2) when you hold a loot / pick-up key next to a pin.
// An in-game panel (toggle key, default F11) switches the feature, each method and every category on/off.
public class AutoMarkDone : Script
{
    class Pin { public string Id, Name; public int Cat; public float X, Y, Z; }
    class Row { public int Kind; public string Label; public int Idx; } // Kind: 0 toggle, 1 group, 2 category, 3 select-all, 4 Auto Unmark per category

    static readonly string[] CatNames = {
        "Chapter 1","Chapter 2","Chapter 3","Chapter 4","Chapter 5","Chapter 6","Epilogue 1","Epilogue 2","Side Mission","Camp Job",
        "Bounty Poster","Cigarette Card","Dinosaur Bones","Dreamcatcher","Exotic","Grave","Hunting Request","Item Request","Legendary Animals","Legendary Fish","Point of Interest","Robbery","Rock Carving","Shack","Treasure",
        "Gang Hideout","Random Event","Stranger",
        "Camp","Easter Egg","Landmark","Misc",
        "Item","Loot","Weapon","Wild Horse" };
    static readonly string[] GroupNames = { "MISSIONS", "COLLECTIBLES", "EVENTS", "OTHER", "PICKUPS" };
    static readonly int[] GroupOf = { 0,0,0,0,0,0,0,0,0,0, 1,1,1,1,1,1,1,1,1,1,1,1,1,1,1, 2,2,2, 3,3,3,3, 4,4,4,4 };

    // ---------- settings (AutoMarkDone.ini) ----------
    float vertical = 6.0f;
    bool onFootOnly = true, notify = true;
    Keys toggleKey = Keys.F10;
    string settingsPath;
    HashSet<int> weaponCats = new HashSet<int> { 34 };
    HashSet<int> lootCats = new HashSet<int> { 32, 33 };   // Item, Loot (weapons use the weapon key only)
    string[] manualKeys = { "K" };
    string padCombo = "LS+RS";   // controller combo for manual mark ("" = off); ini manualPad, the F11 menu choice wins
    float manualRadius = 15f, manualVertical = 30f;
    float eventRadius = 3.0f, itemRadius = 10f, weaponRadius = 6f, lootRadius = 8f;   // pickup event reach: loot 3 m, collectible items 10 m (hats, gems sit far from their pin), weapons 6 m
    HashSet<int> eventCats = new HashSet<int> { 24, 15, 16 };   // collectibles, treasure, graves, hunting requests
    float collectRadius = 6.0f, catchupRadius = 10.0f, dcPinRange = 12f, carvingRadius = 25f;   // carvingRadius: rock carving pins are hundreds of metres apart, but a pin can sit 15+ m from the carving
    bool dcAuto = true;
    bool shackAuto = true; float shackRadius = 10f, shackHold = 10f, shackVertical = 10f;
    string eraserReverse = "report";
    bool probeItems = false, logMissions = false; bool logEvents = false, legendaryOn = true, journalAuto = true; float journalRadius = 30f;
    float uiScale = 0.30f, uiX = 0.012f, uiY = 0.03f, uiW = 0.20f, uiH = 0.94f;
    bool uiRectCentered = true;
    int uiSize = 1; float sz = 1f, uiScale0, uiW0;   // UI size: 0 small, 1 medium (the original look), 2 large. Applied live, no reload needed.
    static readonly string[] SizeNames = { "Small", "Medium", "Large" };
    static readonly float[] SizeMul = { 0.85f, 1f, 1.2f };
    Keys reportKey = Keys.F7;
    bool orderSet;
    bool uiRight = true;   // keep the windows on the right edge so they never sit over the minimap
    void ApplySize() { sz = SizeMul[uiSize]; uiScale = uiScale0 * sz; uiW = uiW0 * sz; if (uiRight) uiX = 0.99f - (2 * uiW + 0.008f); }

    // ---------- runtime state ----------
    readonly List<Pin> pins = new List<Pin>();
    readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string dir, minePath, logPath, statePath;
    bool master = true, catchUp = true, lootOn = true, manualOn = true;   // master = Live Tracking
    readonly bool[] catOn = new bool[36];
    DateTime lastMtime = DateTime.MinValue;
    int lastCheck;
    // ui
    bool uiOpen; int scroll, sel;
    readonly List<Row> rows = new List<Row>(), rowsL = new List<Row>();   // rows = categories (right panel), rowsL = settings (left panel)
    readonly bool[] unmarkCat = { true, true, true, true, true, true, true, true, true, true, true, true, true };   // Clean Up per category (no longer in the menu: all follow the Clean Up switch) per category: 0 cards, 1 bones, 2 rock carvings, 3 legendary fish, 4 points of interest, 5 dreamcatchers, 6 bounty posters, 7 hunting requests, 8 graves, 9 treasures, 10 legendary animals, 11 item requests
    static readonly string[] UnmarkNames = { "Cards", "Bones", "Rock carvings", "Legendary fish", "Points of Interest", "Dreamcatchers", "Bounty posters", "Hunting requests", "Graves", "Treasures", "Legendary animals", "Item requests", "Items and weapons" };
    static int UnmarkIdx(int pinCat) { return pinCat == 11 ? 0 : pinCat == 12 ? 1 : pinCat == 22 ? 2 : pinCat == 19 ? 3 : -1; }
    readonly int[] catTotal = new int[36], catDone = new int[36];
    int lastCount; bool prevClick;
    readonly Dictionary<int, bool> prevKey = new Dictionary<int, bool>();
    // toast
    string toast; int toastUntil; bool toastHint;
    string[] toastExtra; string toastExtraOwner;   // extra boxes stacked under the main toast; only drawn while 'toast' is still the same string
    Pin lastMarked; int undoUntil; const int ToastMs = 5000;
    IntPtr gameWnd = IntPtr.Zero;

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [StructLayout(LayoutKind.Sequential)] struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int XGet14(int i, out XState s);
    [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")] static extern int XGet13(int i, out XState s);
    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int XGet910(int i, out XState s);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref PT p);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }

    // ---------- direct access to the All Map Markers pin table (analysed for AllMapMarkers.asi v5, stamp 0x6afff5c6) ----------
    const uint ExpectedStamp = 0x6afff5c6;
    const long OffPinsData = 0xE4390, OffPinsLen = 0xE4398, OffCache = 0xE4420, OffCache2 = 0xE4430;
    const int PinStride = 0x58, OffDone = 0x38, OffLater = 0x39;
    IntPtr modBase = IntPtr.Zero;
    bool memOk, memTried;
    readonly Dictionary<string, long> memIndex = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

    bool InitMem()
    {
        if (memTried) return memOk;
        try
        {
            if (modBase == IntPtr.Zero) foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
                if (m.ModuleName.Equals("AllMapMarkers.asi", StringComparison.OrdinalIgnoreCase)) { modBase = m.BaseAddress; break; }
            if (modBase == IntPtr.Zero) { memTried = true; Log("Mod module not found; using file fallback"); return false; }
            int pe = Marshal.ReadInt32(modBase, 0x3C);
            uint stamp = (uint)Marshal.ReadInt32(modBase, pe + 8);
            if (stamp != ExpectedStamp) { memTried = true; Log("AllMapMarkers.asi version differs (" + stamp.ToString("x") + "); using file fallback"); return false; }
            long data = Marshal.ReadInt64(modBase, (int)OffPinsData), len = Marshal.ReadInt64(modBase, (int)OffPinsLen);
            if (data == 0 || len < 1000 || len > 100000) return false; // mod not initialised yet, retry later
            memIndex.Clear();
            // each entry starts with a pointer to the pin's id text. Match on that, never on position: several pins share a spot.
            var byId = new Dictionary<string, Pin>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pins) byId[p.Id] = p;
            int matched = 0;
            for (long i = 0; i < len; i++)
            {
                IntPtr text = new IntPtr(Marshal.ReadInt64(new IntPtr(data + i * PinStride)));
                if (text == IntPtr.Zero || Marshal.ReadByte(text, 6) != 0) continue;   // ids are exactly 6 characters
                Pin pn;
                if (byId.TryGetValue(Marshal.PtrToStringAnsi(text, 6), out pn) && !memIndex.ContainsKey(pn.Id)) { memIndex[pn.Id] = i; matched++; }
            }
            Log("Mod pin table: " + len + " entries at " + data.ToString("x") + ", matched " + matched + " of " + pins.Count);
            memTried = true;
            if (matched < pins.Count / 2) { Log("Too few matches; using file fallback"); return false; }
            memOk = true; return true;
        }
        catch (Exception e) { memTried = true; Log("InitMem error: " + e.Message); return false; }
    }

    bool MemIsDone(string id)
    {
        long i; if (!memOk || !memIndex.TryGetValue(id, out i)) return false;
        long data = Marshal.ReadInt64(modBase, (int)OffPinsData);
        return Marshal.ReadByte(new IntPtr(data + i * PinStride + OffDone)) != 0;
    }

    bool MemMarkDone(string id)
    {
        long i; if (!memOk || !memIndex.TryGetValue(id, out i)) return false;
        long data = Marshal.ReadInt64(modBase, (int)OffPinsData), len = Marshal.ReadInt64(modBase, (int)OffPinsLen);
        if (i >= len) return false;
        IntPtr pp = new IntPtr(data + i * PinStride);
        Marshal.WriteByte(pp, OffLater, 0);
        Marshal.WriteByte(pp, OffDone, 1);
        // same cache reset the mod performs after toggling a pin
        Marshal.WriteInt64(modBase, (int)OffCache, 0); Marshal.WriteInt64(modBase, (int)OffCache + 8, 0); Marshal.WriteInt64(modBase, (int)OffCache2, 0);
        return true;
    }

    // ---------- init ----------
    public AutoMarkDone()
    {
        try
        {
            string root = GameRoot();
            dir = Path.Combine(root, "scripts", "AutoMarkDone");
            minePath = Path.Combine(dir, "auto_done.txt");
            logPath = Path.Combine(dir, "AutoMarkDone.log");
            statePath = Path.Combine(dir, "AutoMarkDone.state");
            settingsPath = Path.Combine(root, "AllMapMarkers", "settings.json");
            Log("Starting. Game root: " + root);
            for (int i = 0; i < 36; i++) catOn[i] = true;
            LoadIni(); reverseUnmark = eraserReverse == "unmark"; LoadPins(); LoadState(); LoadExotic(); LoadBoneLearned(); LoadJournalPairs();
            if (File.Exists(minePath)) foreach (var l in File.ReadAllLines(minePath)) if (l.Trim().Length == 6) mine.Add(l.Trim());
            foreach (var p in pins) if (p.Cat >= 0 && p.Cat < 36) catTotal[p.Cat]++;
            BuildRows();
            uiScale0 = uiScale; uiW0 = uiW; ApplySize();
            Log("Loaded " + pins.Count + " pins");
        }
        catch (Exception e) { Log("Init error: " + e); }
        Interval = 0;
        Tick += OnTick;
        KeyDown += OnKeyDown;
        try { Aborted += delegate { PauseGame(false); }; } catch { }
    }

    static string GameRoot()
    {
        try
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string d = Path.GetDirectoryName(exe);
            if (Directory.Exists(Path.Combine(d, "scripts"))) return d;
        }
        catch { }
        string[] c = { Environment.CurrentDirectory, AppDomain.CurrentDomain.BaseDirectory };
        foreach (var d in c) if (d != null && Directory.Exists(Path.Combine(d, "scripts", "AutoMarkDone"))) return d;
        return Environment.CurrentDirectory;
    }

    void Log(string s)
    {
        string line = DateTime.Now.ToString("HH:mm:ss ") + s + "\r\n";
        try { File.AppendAllText(logPath, line); }
        catch { try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "AutoMarkDone.log"), line); } catch { } }
    }

    static bool B(string v) { v = v.ToLowerInvariant(); return v == "1" || v == "true" || v == "yes" || v == "on"; }
    static string[] List(string v) { return v.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries); }

    void LoadIni()
    {
        var p = Path.Combine(dir, "AutoMarkDone.ini");
        if (!File.Exists(p)) return;
        foreach (var raw in File.ReadAllLines(p))
        {
            var l = raw; int c = l.IndexOf(';'); if (c >= 0) l = l.Substring(0, c);
            l = l.Trim(); if (l.Length == 0 || l[0] == '#') continue;
            int i = l.IndexOf('='); if (i < 0) continue;
            string k = l.Substring(0, i).Trim().ToLowerInvariant(), v = l.Substring(i + 1).Trim();
            float f; bool isF = float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
            switch (k)
            {
                case "vertical": if (isF) vertical = f; break;
                case "manualradius": if (isF) manualRadius = f; break;
                case "manualvertical": if (isF) manualVertical = f; break;
                case "manualkeys": manualKeys = List(v); break;
                case "manualpad": padCombo = v.Trim(); break;
                case "lootcategories": lootCats.Clear(); foreach (var t in List(v)) { int cc; if (int.TryParse(t, out cc)) lootCats.Add(cc); } break;
                case "onfootonly": onFootOnly = B(v); break;
                case "notify": notify = B(v); break;
                case "togglekey": try { toggleKey = (Keys)Enum.Parse(typeof(Keys), v, true); } catch { } break;
                case "settingspath": if (v.Length > 0) settingsPath = v; break;
                case "blacklistcategories": // default "off" categories, used until the in-game panel has been saved once
                    for (int n = 0; n < 36; n++) catOn[n] = true;
                    foreach (var t in List(v)) { int cc; if (int.TryParse(t, out cc) && cc >= 0 && cc < 36) catOn[cc] = false; }
                    break;
                case "weaponcategories": weaponCats.Clear(); foreach (var t in List(v)) { int cc; if (int.TryParse(t, out cc)) weaponCats.Add(cc); } break;
                case "eventradius": if (isF) eventRadius = f; break;
                case "itemradius": if (isF) itemRadius = f; break;
                case "lootradius": if (isF) lootRadius = f; break;
                case "weaponradius": if (isF) weaponRadius = f; break;
                case "logevents": logEvents = B(v); break;
                case "eventcategories": eventCats.Clear(); foreach (var t in List(v)) { int cc; if (int.TryParse(t, out cc)) eventCats.Add(cc); } break;
                case "collectradius": if (isF) collectRadius = f; break;
                case "dreamcatcherauto": dcAuto = B(v); break;
                case "bountyauto": bountyAuto = B(v); break;
                case "huntingauto": huntingAuto = B(v); break;
                case "graveauto": graveAuto = B(v); break;
                case "treasureauto": treasureAuto = B(v); break;
                case "itemrequestauto": itemAuto = B(v); break;
                case "exoticlater": exoticOn = B(v); break;
                case "shackauto": shackAuto = B(v); break;
                case "shackradius": if (isF) shackRadius = f; break;
                case "shackhold": if (isF) shackHold = f; break;
                case "shackvertical": if (isF) shackVertical = f; break;
                case "catchupradius": if (isF) catchupRadius = f; break;
                case "carvingradius": if (isF) carvingRadius = f; break;
                case "eraserreverse": eraserReverse = v.ToLowerInvariant(); break;
                case "legendaryauto": legendaryOn = B(v); break;
                case "probeitems": probeItems = B(v); break;
                case "logmissions": logMissions = B(v); break;
                case "journalauto": journalAuto = B(v); break;
                case "journalradius": journalRadius = F(v); break;
                case "uiscale": if (isF) uiScale = f; break;
                case "uix": if (isF) uiX = f; break;
                case "uiright": uiRight = B(v); break;
                case "uiy": if (isF) uiY = f; break;
                case "uiwidth": if (isF) uiW = f; break;
                case "uiheight": if (isF) uiH = f; break;
                case "uirectcentered": uiRectCentered = B(v); break;
                case "uisize": { string lv = v.ToLowerInvariant(); uiSize = (lv == "small" || lv == "0") ? 0 : (lv == "large" || lv == "2") ? 2 : 1; break; }
                case "wheelinvert": wheelInvert = B(v); break;
                case "reportkey": try { reportKey = (Keys)Enum.Parse(typeof(Keys), v, true); } catch { } break;
            }
        }
    }

    void LoadPins()
    {
        foreach (var l in File.ReadAllLines(Path.Combine(dir, "pins.csv"), Encoding.UTF8))
        {
            var a = l.Split(';'); if (a.Length < 6) continue;
            pins.Add(new Pin { Id = a[0], X = F(a[1]), Y = F(a[2]), Z = F(a[3]), Cat = int.Parse(a[4]), Name = a[5] });
        }
    }
    static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

    void LoadState()
    {
        if (!File.Exists(statePath)) return;
        bool itemsv = false;
        foreach (var l in File.ReadAllLines(statePath))
        {
            int i = l.IndexOf('='); if (i < 0) continue;
            string k = l.Substring(0, i).Trim().ToLowerInvariant(), v = l.Substring(i + 1).Trim();
            if (k == "master") master = B(v);
            else if (k == "catchup") catchUp = B(v);
            else if (k == "hunt") huntMode = B(v);
            else if (k == "spoiler") spoilerMode = B(v);
            else if (k == "exotic") exoticOn = B(v);
            else if (k == "manual") manualOn = B(v);
            else if (k == "reverse") reverseUnmark = B(v);
            else if (k == "itemsv") itemsv = true;
            else if (k == "uisize") { int un; if (int.TryParse(v, out un) && un >= 0 && un < 3) uiSize = un; }
            else if (k == "padcombo") padCombo = v.Trim();
            else if (k == "notify") notify = B(v);
            else if (k == "onfoot") onFootOnly = B(v);
            else if (k == "off") { for (int n = 0; n < 36; n++) catOn[n] = true; foreach (var t in List(v)) { int cc; if (int.TryParse(t, out cc) && cc >= 0 && cc < 36) catOn[cc] = false; } }
        }
    }

    List<string> UnmarkOff() { var l = new List<string>(); for (int i = 0; i < unmarkCat.Length; i++) if (!unmarkCat[i]) l.Add(i.ToString()); return l; }

    void SaveState()
    {
        try
        {
            var off = new List<string>();
            for (int i = 0; i < 36; i++) if (!catOn[i]) off.Add(i.ToString());
            File.WriteAllText(statePath, "master=" + (master ? 1 : 0) + "\r\ncatchup=" + (catchUp ? 1 : 0) + "\r\nhunt=" + (huntMode ? 1 : 0) + "\r\nspoiler=" + (spoilerMode ? 1 : 0) + "\r\nexotic=" + (exoticOn ? 1 : 0) + "\r\nmanual=" + (manualOn ? 1 : 0) + "\r\nreverse=" + (reverseUnmark ? 1 : 0) + "\r\nnotify=" + (notify ? 1 : 0) + "\r\nonfoot=" + (onFootOnly ? 1 : 0) + "\r\nuisize=" + uiSize + "\r\npadcombo=" + padCombo + "\r\nitemsv=1\r\nunmarkoff=" + string.Join(",", UnmarkOff()) + "\r\noff=" + string.Join(",", off.ToArray()) + "\r\n");
        }
        catch (Exception e) { Log("State save error: " + e.Message); }
    }

    // ---------- done-state file (fallback / persistence) ----------
    static readonly Regex DoneRx = new Regex("\"done\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
    static readonly Regex IdRx = new Regex("\"([0-9A-Fa-f]{6})\"");

    bool RefreshDone()
    {
        try
        {
            var m = File.GetLastWriteTimeUtc(settingsPath);
            if (m == lastMtime) return true;
            var txt = File.ReadAllText(settingsPath);
            var mt = DoneRx.Match(txt); if (!mt.Success) return false;
            done.Clear();
            foreach (Match id in IdRx.Matches(mt.Groups[1].Value)) done.Add(id.Groups[1].Value);
            lastMtime = m;
            var missing = new List<string>();
            foreach (var id in mine) if (!done.Contains(id)) missing.Add(id);
            if (missing.Count > 0 && !memOk) { Log("Restoring " + missing.Count + " auto-marked pins"); WriteDone(missing); }
            return true;
        }
        catch (Exception e) { Log("Read error: " + e.Message); return false; }
    }

    void WriteDone(List<string> add)
    {
        var txt = File.ReadAllText(settingsPath);
        var mt = DoneRx.Match(txt); if (!mt.Success) return;
        var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match id in IdRx.Matches(mt.Groups[1].Value)) ids.Add(id.Groups[1].Value.ToUpperInvariant());
        foreach (var a in add) ids.Add(a.ToUpperInvariant());
        var sb = new StringBuilder("\"done\": [\n");
        int n = 0;
        foreach (var id in ids) { sb.Append("            \"").Append(id).Append('"'); if (++n < ids.Count) sb.Append(','); sb.Append('\n'); }
        sb.Append("        ]");
        var nt = txt.Substring(0, mt.Index) + sb + txt.Substring(mt.Index + mt.Length);
        var tmp = settingsPath + ".amd.tmp";
        File.WriteAllText(tmp, nt, new UTF8Encoding(false));
        File.Copy(tmp, settingsPath, true); File.Delete(tmp);
        foreach (var a in add) done.Add(a);
        lastMtime = File.GetLastWriteTimeUtc(settingsPath);
    }

    bool IsDone(Pin p) { return done.Contains(p.Id) || (memOk && MemIsDone(p.Id)); }
    bool Eligible(Pin p) { return p.Cat >= 0 && p.Cat < 36 && catOn[p.Cat] && !IsDone(p); }
    bool NotDone(Pin p) { return !IsDone(p); }

    void MarkDone(Pin pin, string how)
    {
        bool live = MemMarkDone(pin.Id);
        try { WriteDone(new List<string> { pin.Id }); } catch (Exception we) { Log("File write error: " + we.Message); }
        mine.Add(pin.Id);
        try { File.AppendAllText(minePath, pin.Id + "\r\n"); } catch { }
        Log("Marked " + pin.Id + " " + pin.Name + " [" + how + "]" + (live ? " (live)" : " (file only)"));
        lastMarked = pin; undoUntil = Game.GameTime + ToastMs;
        if (notify) { toast = pin.Cat == 17 ? "Found a requested item" + (spoilerMode ? "" : ": " + pin.Name) : Verb(pin.Cat) + ": " + pin.Name; toastUntil = Game.GameTime + ToastMs; toastHint = manualOn; }
    }

    // what the live toast says for each kind of pin
    static string Verb(int cat)
    {
        switch (cat)
        {
            case 23: case 20: case 12: case 13: case 11: case 22: case 30: return "Discovered";   // shacks, places, bones, dreamcatchers, cards, rock carvings, landmarks
            case 10: case 16: return "Started";      // bounty posters, hunting requests
            case 18: return "Hunted";                // legendary animals
            case 19: return "Caught";                // legendary fish (fires once it is carried on the horse, not when mailed)
            case 24: return "Unearthed";             // treasure
            case 32: return "Collected";             // items
            case 33: return "Looted";
            case 34: return "Acquired";              // weapons
            case 15: return "Visited";               // graves
            case 14: return "Picked";                // exotics
            case 21: return "Robbed";
            case 25: return "Cleared";               // gang hideouts
            case 35: return "Tamed";                 // wild horses
            case 28: case 29: return "Found";        // camp, easter eggs
            default: return "Completed";
        }
    }

    // an item request's name says who will ask for what, so Spoiler Proof keeps it out of notifications
    string ShownName(Pin p) { return p.Cat == 17 && spoilerMode ? "a requested item" : p.Name; }

    // Undo the last marking (pressing the manual key again while the notification is still showing)
    bool UndoAvailable() { return lastMarked != null && Game.GameTime < undoUntil && undoUntil - Game.GameTime <= ToastMs + 100; }

    // Clears a done mark without the toast / undo bookkeeping (used by the reverse eraser).
    void UnmarkPin(Pin pin, string how)
    {
        long i;
        if (memOk && memIndex.TryGetValue(pin.Id, out i))
        {
            long data = Marshal.ReadInt64(modBase, (int)OffPinsData);
            Marshal.WriteByte(new IntPtr(data + i * PinStride + OffDone), 0);
            Marshal.WriteInt64(modBase, (int)OffCache, 0); Marshal.WriteInt64(modBase, (int)OffCache + 8, 0); Marshal.WriteInt64(modBase, (int)OffCache2, 0);
        }
        try { RemoveDone(pin.Id); } catch (Exception e) { Log("File write error: " + e.Message); }
        mine.Remove(pin.Id);
        try { File.WriteAllLines(minePath, new List<string>(mine).ToArray()); } catch { }
        Log("Unmarked " + pin.Id + " " + pin.Name + " [" + how + "]");
        CountMark(-1); AddReport("Unmarked: " + pin.Name + " (" + (pin.Cat >= 0 && pin.Cat < CatNames.Length ? CatNames[pin.Cat] : "Other") + ")");
    }

    void UndoLast()
    {
        Pin pin = lastMarked; lastMarked = null;
        if (pin == null) return;
        long i;
        if (memOk && memIndex.TryGetValue(pin.Id, out i))
        {
            long data = Marshal.ReadInt64(modBase, (int)OffPinsData);
            Marshal.WriteByte(new IntPtr(data + i * PinStride + OffDone), 0);
            Marshal.WriteInt64(modBase, (int)OffCache, 0); Marshal.WriteInt64(modBase, (int)OffCache + 8, 0); Marshal.WriteInt64(modBase, (int)OffCache2, 0);
        }
        try { RemoveDone(pin.Id); } catch (Exception e) { Log("File write error: " + e.Message); }
        mine.Remove(pin.Id);
        try { File.WriteAllLines(minePath, new List<string>(mine).ToArray()); } catch { }
        Log("Undone " + pin.Id + " " + pin.Name);
        if (notify) { toast = "Undone: " + ShownName(pin); toastUntil = Game.GameTime + 2500; toastHint = false; }
    }

    void RemoveDone(string id)
    {
        var txt = File.ReadAllText(settingsPath);
        var mt = DoneRx.Match(txt); if (!mt.Success) return;
        var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in IdRx.Matches(mt.Groups[1].Value)) ids.Add(m.Groups[1].Value.ToUpperInvariant());
        ids.Remove(id.ToUpperInvariant()); done.Remove(id);
        var sb = new StringBuilder("\"done\": [\n");
        int n = 0;
        foreach (var x in ids) { sb.Append("            \"").Append(x).Append('"'); if (++n < ids.Count) sb.Append(','); sb.Append('\n'); }
        sb.Append("        ]");
        var tmp = settingsPath + ".amd.tmp";
        File.WriteAllText(tmp, txt.Substring(0, mt.Index) + sb + txt.Substring(mt.Index + mt.Length), new UTF8Encoding(false));
        File.Copy(tmp, settingsPath, true); File.Delete(tmp);
        lastMtime = File.GetLastWriteTimeUtc(settingsPath);
    }

    // ---------- input helpers ----------
    static int Vk(string name)
    {
        try { return (int)(Keys)Enum.Parse(typeof(Keys), name, true); } catch { return 0; }
    }
    bool GameFocused()
    {
        if (gameWnd == IntPtr.Zero) { try { gameWnd = Process.GetCurrentProcess().MainWindowHandle; } catch { } }
        return gameWnd == IntPtr.Zero || GetForegroundWindow() == gameWnd;
    }
    bool KeyHeld(int vk) { return vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0; }
    bool KeyEdge(int vk)
    {
        bool d = KeyHeld(vk), p; prevKey.TryGetValue(vk, out p); prevKey[vk] = d; return d && !p;
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == toggleKey) { uiOpen = !uiOpen; if (uiOpen) RecountDone(); }
        else if (e.KeyCode == reportKey) { if (repOpen) CloseReport(); else OpenReport(); }
        else if (e.KeyCode == Keys.Escape && repOpen) CloseReport();
        else if (e.KeyCode == Keys.Escape && uiOpen) uiOpen = false;
    }

    // ---------- main loop (every frame) ----------
    void OnTick(object sender, EventArgs e)
    {
        try
        {
            int now = Game.GameTime;
            if (uiOpen || repOpen) PrepareOverlay();
            if (!memTried && now > 8000) InitMem();
            if (now > 16000) PollCollectables(now, Game.Player.Character);
            if (master && legendaryOn && now > 17000) PollAnimalSkin(now, Game.Player.Character);
            if (journalAuto && now > 15000) PollJournal(now, Game.Player.Character);
            if (now > 16000) PollRecords(now);
            if (master && shackAuto && now > 16000) PollShack(now, Game.Player.Character);
            if (now - lastCheck > 5000 || lastCheck > now) { lastCheck = now; RefreshDone(); }

            if (uiOpen) DrawPanel();
            if (repOpen) { DrawReport(); HandleReport(); } else if (uiOpen) HandleUi();
            if (toast != null)
            {
                // never draw over the journal / menus / camera-controlled screens: drawing there left the journal pages as a glitched pattern
                if (OverlayBlocked()) toastUntil = now + ToastMs;   // hold the toast, show it again afterwards
                else if (now < toastUntil) { SetOrder(); DrawToast(toast); } else toast = null;
            }
            ResetOrder();
            if (toast == null && nextToast != null) { toast = nextToast; nextToast = null; toastUntil = now + ToastMs; toastHint = false; }

            if (pins.Count == 0 || uiOpen || repOpen || Game.IsPaused || Game.IsCutsceneActive) return;
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists() || ped.IsDead) return;

            PollExotic(now);
            PollSpoiler(now);
            if (manualOn) ManualMark(ped);
            if (master && lootOn) PollPickupEvents(ped, now);
            if (master && lootOn) { PollKnownItems(ped, now); PollKnownWeapons(ped, now); }
            if (probeItems && now > 18000) { ProbeEvents(ped, now); ProbeInventory(ped, now); }
        }
        catch (Exception ex) { Log("Tick error: " + ex.Message); }
    }

    // reach of a Loot pin = lootRadius, shortened to (distance to the nearest other Loot pin - 1 m) so neighbours never compete, never below eventRadius
    readonly Dictionary<string, float> lootReach = new Dictionary<string, float>();
    float LootReach(Pin pin)
    {
        float r;
        if (lootReach.TryGetValue(pin.Id, out r)) return r;
        float nn = float.MaxValue;
        foreach (var q in pins) if (q.Cat == 33 && q != pin) { float dx = q.X - pin.X, dy = q.Y - pin.Y, d = (float)Math.Sqrt(dx * dx + dy * dy); if (d < nn) nn = d; }
        r = Math.Min(lootRadius, Math.Max(eventRadius, nn - 1f));
        lootReach[pin.Id] = r; return r;
    }
    Pin NearestLoot(Vector3 pos)
    {
        if (!lootCats.Contains(33)) return null;
        Pin best = null; float bestD = float.MaxValue;
        foreach (var q in pins)
        {
            if (q.Cat != 33 || !Eligible(q) || Math.Abs(q.Z - pos.Z) > vertical) continue;
            float d = Dist2D(q, pos);
            if (d <= LootReach(q) && d < bestD) { best = q; bestD = d; }
        }
        return best;
    }

    Pin Nearest(Vector3 p, float r, float vert, Func<Pin, bool> filter)
    {
        Pin best = null; float bestD = r * r;
        foreach (var pin in pins)
        {
            float dx = pin.X - p.X, dy = pin.Y - p.Y, d2 = dx * dx + dy * dy;
            if (d2 > bestD) continue;
            if (Math.Abs(pin.Z - p.Z) > vert) continue;
            if (filter != null && !filter(pin)) continue;
            best = pin; bestD = d2;
        }
        return best;
    }

    // Manual hotkey (default K): marks the nearest not-done marker, no need to open the map. Ignores the category switches
    // (so Legendary Animals etc. can be marked by hand). If All Map Markers' own map is open, the mod itself handles K
    // (it toggles the selected pin); we detect that by watching its done flags for a moment and then stay out of the way.
    int manualAt = -1, manualCount;
    int CountDone()
    {
        long data = Marshal.ReadInt64(modBase, (int)OffPinsData), len = Marshal.ReadInt64(modBase, (int)OffPinsLen);
        int n = 0;
        for (long i = 0; i < len; i++) if (Marshal.ReadByte(new IntPtr(data + i * PinStride + OffDone)) != 0) n++;
        return n;
    }

    // ---------- controller combo ----------
    // Two sources are read and OR-ed, so it works with or without Steam Input: XInput directly (Xbox pads, and anything Steam Input
    // or a driver presents as an Xbox pad) and the game's own gamepad controls (what RDR2 itself sees, e.g. a DualShock/DualSense).
    static readonly string[] PadPresets = { "", "LS+RS", "LB+RB", "LB+A", "LB+X", "LB+Down", "LT+RT" };
    static readonly string[] PadTok = { "A", "B", "X", "Y", "LB", "RB", "LS", "RS", "UP", "DOWN", "LEFT", "RIGHT", "BACK", "START", "LT", "RT" };
    static readonly ushort[] PadMask = { 0x1000, 0x2000, 0x4000, 0x8000, 0x0100, 0x0200, 0x0040, 0x0080, 0x0001, 0x0002, 0x0004, 0x0008, 0x0020, 0x0010, 0, 0 };
    static readonly string[] PadCtl = { "INPUT_FRONTEND_ACCEPT", "INPUT_FRONTEND_CANCEL", "INPUT_FRONTEND_X", "INPUT_FRONTEND_Y", "INPUT_FRONTEND_LB", "INPUT_FRONTEND_RB", "INPUT_FRONTEND_LS", "INPUT_FRONTEND_RS", "INPUT_FRONTEND_UP", "INPUT_FRONTEND_DOWN", "INPUT_FRONTEND_LEFT", "INPUT_FRONTEND_RIGHT", "INPUT_FRONTEND_SELECT", "INPUT_FRONTEND_PAUSE_ALTERNATE", "INPUT_FRONTEND_LT", "INPUT_FRONTEND_RT" };
    uint[] padHash; int xiMode; bool padPrev, padLogged, xiHave; string padParsedFor; int[] padIdx = new int[0];

    static string PadText(string c) { return string.IsNullOrEmpty(c) ? "Off" : c.Replace("+", " + "); }

    void PadParse()
    {
        if (padParsedFor == padCombo) return;
        padParsedFor = padCombo; var l = new List<int>();
        foreach (var t0 in (padCombo ?? "").Split('+'))
        {
            string t = t0.Trim().ToUpperInvariant().Replace("DPAD", "");
            if (t == "L1") t = "LB"; else if (t == "R1") t = "RB"; else if (t == "L2") t = "LT"; else if (t == "R2") t = "RT"; else if (t == "L3") t = "LS"; else if (t == "R3") t = "RS";
            else if (t == "CROSS") t = "A"; else if (t == "CIRCLE") t = "B"; else if (t == "SQUARE") t = "X"; else if (t == "TRIANGLE") t = "Y"; else if (t == "SELECT") t = "BACK";
            int ix = Array.IndexOf(PadTok, t); if (ix >= 0 && !l.Contains(ix)) l.Add(ix);
        }
        padIdx = l.ToArray();
    }

    bool XRead(out XState best)
    {
        best = new XState(); bool any = false; ushort btn = 0; byte lt = 0, rt = 0;
        for (int i = 0; i < 4; i++)
        {
            XState st; int r;
            try
            {
                if (xiMode == 0) { try { r = XGet14(i, out st); xiMode = 14; } catch (DllNotFoundException) { try { r = XGet13(i, out st); xiMode = 13; } catch (DllNotFoundException) { r = XGet910(i, out st); xiMode = 910; } } }
                else r = xiMode == 14 ? XGet14(i, out st) : xiMode == 13 ? XGet13(i, out st) : XGet910(i, out st);
            }
            catch (Exception) { xiMode = -1; return false; }
            if (r != 0) continue;
            any = true; btn |= st.Buttons; if (st.LT > lt) lt = st.LT; if (st.RT > rt) rt = st.RT;
        }
        best.Buttons = btn; best.LT = lt; best.RT = rt; return any;
    }

    bool PadComboDown()
    {
        PadParse();
        if (padIdx.Length == 0) return false;
        XState xs = new XState(); bool xi = xiMode >= 0 && XRead(out xs);
        if (padHash == null) { padHash = new uint[PadCtl.Length]; try { for (int i = 0; i < PadCtl.Length; i++) padHash[i] = RDR2.Native.MISC.GET_HASH_KEY(PadCtl[i]); } catch { padHash = null; } }
        foreach (int ix in padIdx)
        {
            bool d = false;
            if (xi) d = ix >= 14 ? (ix == 14 ? xs.LT : xs.RT) > 100 : (xs.Buttons & PadMask[ix]) != 0;
            if (!d && padHash != null) { try { d = RDR2.Native.PAD.IS_DISABLED_CONTROL_PRESSED(0, padHash[ix]); if (d && !padLogged) { padLogged = true; Log("Pad button seen through the game controls (" + PadCtl[ix] + ")"); } } catch { } }
            if (!d) return false;
        }
        return true;
    }

    bool PadEdge()
    {
        bool d = PadComboDown(), e = d && !padPrev; padPrev = d; return e;
    }

    void NextPadCombo()
    {
        int i = Array.IndexOf(PadPresets, padCombo); padCombo = PadPresets[(i + 1) % PadPresets.Length];
    }

    string UndoHint()
    {
        string h = manualKeys[0].ToUpperInvariant();
        return string.IsNullOrEmpty(padCombo) ? h : h + " / " + PadText(padCombo);
    }

    void ManualMark(Ped ped)
    {
        int now = Game.GameTime;
        if (manualAt < 0)
        {
            bool pressed = false;
            foreach (var n in manualKeys) if (KeyEdge(Vk(n))) pressed = true;
            if (PadEdge()) pressed = true;
            if (!pressed || !GameFocused()) return;
            if (!memOk) { ManualAction(ped); return; }
            manualCount = CountDone(); manualAt = now + 150;
            return;
        }
        if (now < manualAt && manualAt - now < 5000) return;
        manualAt = -1;
        if (CountDone() != manualCount) { Log("Manual key: the mod handled it (map open)"); return; }
        ManualAction(ped);
    }

    void ManualAction(Ped ped)
    {
        if (UndoAvailable()) { UndoLast(); return; }
        DoManual(ped);
    }

    void DoManual(Ped ped)
    {
        Pin pin = DreamcatcherPin(ped.Position, 4f);   // dreamcatcher markers sit ~6 m off the real prop, so snap to the prop first
        if (pin != null) { MarkDone(pin, "manual-key-dreamcatcher"); return; }
        pin = Nearest(ped.Position, manualRadius, manualVertical, NotDone);
        // collectible markers can sit a few metres off the real item, so they get the wider collectRadius
        if (pin == null && collectRadius > manualRadius) pin = Nearest(ped.Position, collectRadius, manualVertical, delegate (Pin q) { return NotDone(q) && eventCats.Contains(q.Cat) && q.Cat != 16; });
        if (pin == null) { if (notify) { toast = "Nothing to complete within " + manualRadius.ToString("0.#") + " m"; toastUntil = Game.GameTime + 2000; toastHint = false; } return; }
        MarkDone(pin, "manual-key");
    }

    // ---------- pickup events (no key needed) ----------
    // The game raises script events when an item is picked up / a body or plant is looted. We read the event queue every frame
    // and mark the nearest eligible Item / Loot / Weapon pin around the player.
    readonly HashSet<uint> evSeen = new HashSet<uint>();
    int evDataLogged;
    unsafe string EventData(int g, int i, int size = 16)
    {
        try
        {
            ulong[] buf = new ulong[16];
            bool ok;
            fixed (ulong* ptr = buf) ok = RDR2.Native.SCRIPTS.GET_EVENT_DATA(g, i, ptr, size);
            var sb = new StringBuilder(ok ? "" : "(no data) ");
            for (int k = 0; k < 16; k++) if (buf[k] != 0) sb.Append(k).Append('=').Append(buf[k].ToString("x")).Append(' ');
            return sb.ToString();
        }
        catch (Exception ex) { return "error " + ex.Message; }
    }
    // item hash (event word 0, low 32 bits) -> Item / Weapon pin name; only hashes confirmed by a real pickup
    static readonly Dictionary<uint, string> KnownItems = new Dictionary<uint, string> {
        { 0x581C2677u, "Black Merino Sheep" }, { 0xB8B51ED1u, "Shark Tooth Trinket" }, { 0x114A187Bu, "True Tales of Frank Heck, No.102" },
        { 0x31B7B9FEu, "Pump-Action Shotgun" }, { 0x2A5CF9D6u, "Hunter Hatchet" }, { 0x74DC40EDu, "Viking Hatchet" }, { 0xDA54DD53u, "Civil War Knife" },
        { 0xA5E972D7u, "Tomahawk" }, { 0xBCC63763u, "Double Bit Hatchet" }, { 0x0C45B2DEu, "Wide-Blade Knife" } };
    // Items that can reach the satchel without a pickup event (a carcass carried back is looted automatically): watch their count.
    // A rise while you are within 80 m of the pin marks it. The first reading is only the baseline.
    static readonly uint[] SatchelWatch = { 0x581C2677u, 0xB8B51ED1u, 0x114A187Bu };
    readonly Dictionary<uint, int> watchCount = new Dictionary<uint, int>(); int watchNext;
    void PollKnownItems(Ped ped, int now)
    {
        if (now < watchNext || now < 20000) return;
        watchNext = now + 1000;
        try
        {
            int inv = RDR2.Native.Function.Call<bool>(0x7C7E4AB748EA3B07UL, new RDR2.Native.InputArgument[0]) ? 5 : 1;
            foreach (uint h in SatchelWatch)
            {
                int c = RDR2.Native.Function.Call<int>(0xE787F05DFC977BDEUL, new RDR2.Native.InputArgument[] { inv, unchecked((int)h), false });
                int old; bool had = watchCount.TryGetValue(h, out old); watchCount[h] = c;
                if (!had || c <= old) continue;
                string nm = KnownItems[h]; Vector3 pos = ped.Position;
                Pin pin = pins.Find(delegate (Pin q) { return q.Name == nm && Eligible(q) && Dist2D(q, pos) < 80f; });
                Log("Satchel " + Hex(h) + " " + old + " -> " + c + (pin == null ? ", no open pin within 80 m" : ", marking " + pin.Name));
                if (pin != null) MarkDone(pin, "item-in-satchel");
            }
        }
        catch (Exception ex) { Log("Satchel watch error " + ex.Message); watchNext = now + 60000; }
    }
    // Weapons picked up with the interact prompt fire no pickup event, so watch ownership instead: a 0 -> 1 flip marks the pin by name.
    // Hashes seen in real pickups (probe log 2026-12-15). The first reading is only the baseline.
    static readonly KeyValuePair<uint, string>[] WeaponWatch = {
        new KeyValuePair<uint, string>(0x74DC40EDu, "Viking Hatchet"), new KeyValuePair<uint, string>(0x2A5CF9D6u, "Hunter Hatchet"),
        new KeyValuePair<uint, string>(0xBCC63763u, "Double Bit Hatchet"), new KeyValuePair<uint, string>(0x8F0FDE0Eu, "Rusted Double Bit Hatchet"),
        new KeyValuePair<uint, string>(0x0C45B2DEu, "Wide-Blade Knife"), new KeyValuePair<uint, string>(0xA5E972D7u, "Tomahawk"),
        new KeyValuePair<uint, string>(0xDA54DD53u, "Civil War Knife"), new KeyValuePair<uint, string>(0xF79190B4u, "Broken Pirate Sword"),
        new KeyValuePair<uint, string>(0x1C02870Cu, "Hewing Hatchet"), new KeyValuePair<uint, string>(0xE470B7ADu, "Rusted Hunter Hatchet"),
        new KeyValuePair<uint, string>(0x2BC12CDAu, "Antler Knife"), new KeyValuePair<uint, string>(0x7F23B6C7u, "Ancient Tomahawk"),
        new KeyValuePair<uint, string>(0x2250E150u, "Rare Shotgun"), new KeyValuePair<uint, string>(0xE195D259u, "Otis Miller's Revolver") };
    readonly Dictionary<uint, bool> weaponOwned = new Dictionary<uint, bool>(); int weaponNext;
    void PollKnownWeapons(Ped ped, int now)
    {
        if (now < weaponNext || now < 20000) return;
        weaponNext = now + 1000;
        try
        {
            foreach (var kv in WeaponWatch)
            {
                bool own = RDR2.Native.WEAPON.HAS_PED_GOT_WEAPON(ped.Handle, kv.Key, 0, false);
                bool old; bool had = weaponOwned.TryGetValue(kv.Key, out old); weaponOwned[kv.Key] = own;
                if (!had || !own || old) continue;
                string nm = kv.Value; Vector3 pos = ped.Position;
                Pin pin = pins.Find(delegate (Pin q) { return q.Name == nm && Eligible(q) && Dist2D(q, pos) < 80f; });
                Log("Weapon " + Hex(kv.Key) + " now owned" + (pin == null ? ", no open pin within 80 m" : ", marking " + pin.Name));
                if (pin != null) MarkDone(pin, "weapon-owned");
            }
        }
        catch (Exception ex) { Log("Weapon watch error " + ex.Message); weaponNext = now + 60000; }
    }
    static bool IsHatPin(string n) { return n.Contains("Hat") || n.Contains("Helmet") || n.Contains("Sombrero") || n.Contains("Skullcap") || n.Contains("Derby") || n.Contains("Mask"); }
    unsafe uint EventHash(int g, int i, int size)
    {
        try { ulong[] buf = new ulong[16]; bool ok; fixed (ulong* ptr = buf) ok = RDR2.Native.SCRIPTS.GET_EVENT_DATA(g, i, ptr, size); return ok ? (uint)(buf[0] & 0xFFFFFFFFUL) : 0u; }
        catch { return 0u; }
    }
    Dictionary<string, uint> pinItemHash;
    uint PinItemHash(string name)
    {
        if (pinItemHash == null)
        {
            pinItemHash = new Dictionary<string, uint>();
            foreach (var r in ItemRecs) if (r.Hash != 0) pinItemHash[r.Pin] = r.Hash;
            foreach (var kv in KnownItems) pinItemHash[kv.Value] = kv.Key;
        }
        uint h; return pinItemHash.TryGetValue(name, out h) ? h : 0u;
    }
    int evLogged, evNearLogged, evLastAt, lastEvMark = -10000; uint evLastT;
    static readonly uint[] PickupEvents = {
        (uint)eEventType.InventoryItemPickedUp, (uint)eEventType.LootComplete, (uint)eEventType.PlayerCollectedAmbientPickup };

    void PollPickupEvents(Ped ped, int now)
    {
        if (onFootOnly && !ped.IsOnFoot) return;
        for (int g = 0; g < 2; g++)
        {
            int n = RDR2.Native.SCRIPTS.GET_NUMBER_OF_EVENTS(g);
            for (int i = 0; i < n; i++)
            {
                uint t = RDR2.Native.SCRIPTS.GET_EVENT_AT_INDEX(g, i);
                bool pick = Array.IndexOf(PickupEvents, t) >= 0;
                Vector3 pos = ped.Position;
                Pin pin = null;
                if (pick)
                {
                    pin = Nearest(pos, eventRadius, vertical, delegate (Pin q) { return Eligible(q) && (lootCats.Contains(q.Cat) || weaponCats.Contains(q.Cat)); });
                    // Loot: wider reach (lootRadius), but never more than 1 m short of the next Loot pin, and only the closest one is marked
                    Pin lp = NearestLoot(pos);
                    if (lp != null && (pin == null || Dist2D(lp, pos) < Dist2D(pin, pos))) pin = lp;
                    if (pin == null) pin = Nearest(pos, itemRadius, vertical, delegate (Pin q) { return Eligible(q) && q.Cat == 32 && lootCats.Contains(32); });
                    if (pin == null) pin = Nearest(pos, weaponRadius, vertical, delegate (Pin q) { return Eligible(q) && weaponCats.Contains(q.Cat); });
                    if (pin == null) pin = Nearest(pos, collectRadius, vertical, delegate (Pin q) { return Eligible(q) && q.Cat != 15 && q.Cat != 16 && !IsHuntPin(q) && eventCats.Contains(q.Cat); });
                }
                // looting a body or chest next to a weapon pin is not picking the weapon up (Otis Miller's Revolver was marked early): weapons come from the ownership watch
                if (pin != null && t == (uint)eEventType.LootComplete && weaponCats.Contains(pin.Cat)) pin = null;
                // an item pin whose hash we know is only marked by that very item: picking up something else beside it (Arabian Prince book marked early) does not count
                if (pin != null && t == (uint)eEventType.InventoryItemPickedUp && (pin.Cat == 32 || pin.Cat == 34))
                {
                    uint wantH = PinItemHash(pin.Name), gotH = EventHash(g, i, 5);
                    if (wantH != 0 && gotH != 0 && gotH != wantH) { if (logEvents) Log("Pickup " + Hex(gotH) + " is not " + pin.Name + " (" + Hex(wantH) + "), not marking"); pin = null; }
                }
                bool nearColl = logEvents && evNearLogged < 400 && Nearest(pos, 25f, 30f, delegate (Pin q) { return eventCats.Contains(q.Cat) && q.Cat != 16 && NotDone(q); }) != null;
                if (nearColl && !pick && (t != evLastT || now - evLastAt > 1500) && t != (uint)eEventType.PedCreated && t != (uint)eEventType.PedDestroyed)
                {
                    evNearLogged++; evLastT = t; evLastAt = now;
                    Log("Event near collectible g" + g + " " + Enum.ToObject(typeof(eEventType), t) + " (" + t + ")");
                }
                if (logEvents && (t == (uint)eEventType.InventoryItemPickedUp || t == (uint)eEventType.LootComplete) && evDataLogged < 80)
                {
                    evDataLogged++;
                    Log("Event data g" + g + " " + Enum.ToObject(typeof(eEventType), t) + ": " + EventData(g, i));
                }
                if (logEvents && evLogged < 150 && (pick || evSeen.Add(t)))
                {
                    evLogged++;
                    Log("Event g" + g + " " + Enum.ToObject(typeof(eEventType), t) + (pick ? " nearPin=" + (pin == null ? "none" : pin.Id + " " + pin.Name) : ""));
                }
                // items whose hash is known: the pin is found by name, wherever you stand (a sheep wanders 18 m from its pin)
                if (pin == null && t == (uint)eEventType.InventoryItemPickedUp)
                {
                    uint ih = EventHash(g, i, 5); string nm;
                    if (ih != 0 && KnownItems.TryGetValue(ih, out nm))
                    {
                        pin = pins.Find(delegate (Pin q) { return q.Name == nm && Eligible(q) && Dist2D(q, pos) < 80f; });
                        if (pin != null && logEvents) Log("Known item " + Hex(ih) + " -> " + pin.Name);
                    }
                }
                // a hat picked up from a scarecrow or the ground
                if (pin == null && (t == (uint)eEventType.PickupCarriable || t == (uint)eEventType.PlayerHatEquipped))
                    pin = Nearest(pos, 12f, vertical, delegate (Pin q) { return Eligible(q) && q.Cat == 32 && lootCats.Contains(32) && IsHatPin(q.Name); });
                if (pin == null && (t == (uint)eEventType.PickupCarriable || t == (uint)eEventType.PlayerHatEquipped))
                    pin = Nearest(pos, 25f, vertical, delegate (Pin q) { return Eligible(q) && q.Cat == 32 && lootCats.Contains(32) && q.Name == "Pig Mask"; });   // the pig wanders away from its pin
                if (pin == null || now - lastEvMark < 400) continue;
                lastEvMark = now;
                MarkDone(pin, "pickup-event");
            }
        }
    }

    // ---------- probe: Item / Loot / Weapon research (probeItems) ----------
    // Logs every pickup / loot event with its raw data words, your position and the nearest Item, Loot and Weapon pin (even finished ones),
    // plus which candidate weapons you own and how many candidate items are in the satchel. Lines start with "PROBE".
    int probeEvLogged; int probeNext; bool probeNamesLogged;
    readonly Dictionary<string, int> probeState = new Dictionary<string, int>();
    static readonly string[] ProbeWeapons = { "WEAPON_BOW", "WEAPON_BOW_CHARLES", "WEAPON_BOW_IMPROVED", "WEAPON_MELEE_ANCIENT_HATCHET", "WEAPON_MELEE_BROKEN_SWORD", "WEAPON_MELEE_CLEAVER", "WEAPON_MELEE_DAVY_LANTERN", "WEAPON_MELEE_HAMMER", "WEAPON_MELEE_HATCHET", "WEAPON_MELEE_HATCHET_DOUBLE_BIT", "WEAPON_MELEE_HATCHET_DOUBLE_BIT_RUSTED", "WEAPON_MELEE_HATCHET_HEWING", "WEAPON_MELEE_HATCHET_HUNTER", "WEAPON_MELEE_HATCHET_HUNTER_RUSTED", "WEAPON_MELEE_HATCHET_MELEEONLY", "WEAPON_MELEE_HATCHET_VIKING", "WEAPON_MELEE_KNIFE", "WEAPON_MELEE_KNIFE_ANTLER", "WEAPON_MELEE_KNIFE_BEAR", "WEAPON_MELEE_KNIFE_BILL", "WEAPON_MELEE_KNIFE_CHARLES", "WEAPON_MELEE_KNIFE_CIVIL_WAR", "WEAPON_MELEE_KNIFE_DUTCH", "WEAPON_MELEE_KNIFE_HOSEA", "WEAPON_MELEE_KNIFE_JAVIER", "WEAPON_MELEE_KNIFE_JAWBONE", "WEAPON_MELEE_KNIFE_JOHN", "WEAPON_MELEE_KNIFE_KIERAN", "WEAPON_MELEE_KNIFE_LENNY", "WEAPON_MELEE_KNIFE_MICAH", "WEAPON_MELEE_KNIFE_MINER", "WEAPON_MELEE_KNIFE_RUSTIC", "WEAPON_MELEE_KNIFE_SADIE", "WEAPON_MELEE_KNIFE_SEAN", "WEAPON_MELEE_KNIFE_TRADER", "WEAPON_MELEE_KNIFE_UNCLE", "WEAPON_MELEE_KNIFE_VAMPIRE", "WEAPON_MELEE_LANTERN", "WEAPON_MELEE_LANTERN_ELECTRIC", "WEAPON_MELEE_MACHETE", "WEAPON_MELEE_MACHETE_COLLECTOR", "WEAPON_MELEE_MACHETE_HORROR", "WEAPON_MELEE_TORCH", "WEAPON_MELEE_TORCH_CROWD", "WEAPON_PISTOL_M1899", "WEAPON_PISTOL_MAUSER", "WEAPON_PISTOL_MAUSER_DRUNK", "WEAPON_PISTOL_SEMIAUTO", "WEAPON_PISTOL_VOLCANIC", "WEAPON_REPEATER_CARBINE", "WEAPON_REPEATER_CARBINE_SADIE", "WEAPON_REPEATER_EVANS", "WEAPON_REPEATER_HENRY", "WEAPON_REPEATER_LANCASTER", "WEAPON_REPEATER_WINCHESTER", "WEAPON_REPEATER_WINCHESTER_JOHN", "WEAPON_REVOLVER_CATTLEMAN", "WEAPON_REVOLVER_CATTLEMAN_DUALWIELD", "WEAPON_REVOLVER_CATTLEMAN_HOSEA", "WEAPON_REVOLVER_CATTLEMAN_HOSEA_DUALWIELD", "WEAPON_REVOLVER_CATTLEMAN_JOHN", "WEAPON_REVOLVER_CATTLEMAN_KIERAN", "WEAPON_REVOLVER_CATTLEMAN_LENNY", "WEAPON_REVOLVER_CATTLEMAN_MEXICAN", "WEAPON_REVOLVER_CATTLEMAN_PIG", "WEAPON_REVOLVER_CATTLEMAN_SADIE", "WEAPON_REVOLVER_CATTLEMAN_SADIE_DUALWIELD", "WEAPON_REVOLVER_CATTLEMAN_SEAN", "WEAPON_REVOLVER_DOUBLEACTION", "WEAPON_REVOLVER_DOUBLEACTION_DUALWIELD", "WEAPON_REVOLVER_DOUBLEACTION_EXOTIC", "WEAPON_REVOLVER_DOUBLEACTION_GAMBLER", "WEAPON_REVOLVER_DOUBLEACTION_JAVIER", "WEAPON_REVOLVER_DOUBLEACTION_MICAH", "WEAPON_REVOLVER_DOUBLEACTION_MICAH_DUALWIELD", "WEAPON_REVOLVER_LEMAT", "WEAPON_REVOLVER_NAVY", "WEAPON_REVOLVER_NAVY_CROSSOVER", "WEAPON_REVOLVER_SCHOFIELD", "WEAPON_REVOLVER_SCHOFIELD_BILL", "WEAPON_REVOLVER_SCHOFIELD_CALLOWAY", "WEAPON_REVOLVER_SCHOFIELD_DUALWIELD", "WEAPON_REVOLVER_SCHOFIELD_DUTCH", "WEAPON_REVOLVER_SCHOFIELD_DUTCH_DUALWIELD", "WEAPON_REVOLVER_SCHOFIELD_GOLDEN", "WEAPON_REVOLVER_SCHOFIELD_UNCLE", "WEAPON_RIFLE_BOLTACTION", "WEAPON_RIFLE_BOLTACTION_BILL", "WEAPON_RIFLE_ELEPHANT", "WEAPON_RIFLE_ROLLINGBLOCK", "WEAPON_RIFLE_ROLLINGBLOCK_EXOTIC", "WEAPON_RIFLE_SPRINGFIELD", "WEAPON_RIFLE_VARMINT", "WEAPON_SHOTGUN_DOUBLEBARREL", "WEAPON_SHOTGUN_DOUBLEBARREL_EXOTIC", "WEAPON_SHOTGUN_DOUBLEBARREL_UNCLE", "WEAPON_SHOTGUN_PUMP", "WEAPON_SHOTGUN_REPEATING", "WEAPON_SHOTGUN_SAWEDOFF", "WEAPON_SHOTGUN_SAWEDOFF_CHARLES", "WEAPON_SHOTGUN_SEMIAUTO", "WEAPON_SHOTGUN_SEMIAUTO_HOSEA", "WEAPON_SNIPERRIFLE_CARCANO", "WEAPON_SNIPERRIFLE_ROLLINGBLOCK", "WEAPON_SNIPERRIFLE_ROLLINGBLOCK_EXOTIC", "WEAPON_SNIPERRIFLE_ROLLINGBLOCK_LENNY", "WEAPON_THROWN_BOLAS", "WEAPON_THROWN_DYNAMITE", "WEAPON_THROWN_MOLOTOV", "WEAPON_THROWN_POISONBOTTLE", "WEAPON_THROWN_THROWING_KNIVES", "WEAPON_THROWN_THROWING_KNIVES_JAVIER", "WEAPON_THROWN_TOMAHAWK", "WEAPON_THROWN_TOMAHAWK_ANCIENT", "WEAPON_THROWN_TOMAHAWK_MELEEONLY" };
    static readonly string[] ProbeItems = { "DOCUMENT_BOOK_AMERICAN_EDEN", "DOCUMENT_BOOK_AMERICAN_INFERNO", "DOCUMENT_BOOK_ARABIAN_PRINCE", "DOCUMENT_BOOK_ARABIAN_PRINCE_CAMP", "DOCUMENT_BOOK_BLACK_HEART_LADY", "DOCUMENT_BOOK_BLACK_HEART_LADY_CAMP", "DOCUMENT_BOOK_BOY_NEW_YORK", "DOCUMENT_BOOK_BOY_NEW_YORK_CAMP", "DOCUMENT_BOOK_CASTLE_GLEN", "DOCUMENT_BOOK_CASTLE_MOOR", "DOCUMENT_BOOK_DECEITFUL", "DOCUMENT_BOOK_EXISTENCE_OBLIVION", "DOCUMENT_BOOK_FIELD_LAVENDER", "DOCUMENT_BOOK_FORAGING", "DOCUMENT_BOOK_FRANK_HECK", "DOCUMENT_BOOK_FRANK_HECK_CAMP", "DOCUMENT_BOOK_HUNTING", "DOCUMENT_BOOK_JIM_BOY", "DOCUMENT_BOOK_JIM_BOY_CAMP", "DOCUMENT_BOOK_LADY_MANOR", "DOCUMENT_BOOK_REV_DRUG_BIBLE", "DOCUMENT_BOOK_SHREW", "DOCUMENT_BOOK_SHREW_CAMP", "DOCUMENT_LETTER_ELIJAH", "DOCUMENT_MAP_CURATORS_TREASURE", "DOCUMENT_MAP_GENERIC", "DOCUMENT_MAP_GRAVEYARD", "DOCUMENT_MAP_LEGENDARY_ANIMALS", "DOCUMENT_MAP_LEGENDARY_FISH", "DOCUMENT_MAP_ROLE_NATURALIST_LEGENDARY_ANIMAL", "DOCUMENT_MAP_TOWNSECRET_ASB", "DOCUMENT_NOTE_DUTCH_SPEECH", "PROVISION_ANCIENT_ARROWHEAD", "PROVISION_COMP_DUTCH_PIPE", "PROVISION_COMP_HOSEA_BOOK", "PROVISION_COMP_KAREN_SCARF", "PROVISION_COMP_MARYBETH_FOUNTAINPEN", "PROVISION_COMP_MOLLY_MIRROR", "PROVISION_ELECTRIC_LANTERN", "PROVISION_OLD_BRASS_COMPASS", "PROVISION_POCKET_WATCH_GOLD", "PROVISION_POCKET_WATCH_PLATINUM", "PROVISION_POCKET_WATCH_REUTLINGE", "PROVISION_POCKET_WATCH_SILVER", "PROVISION_RS_ABALONE_SHELL_FRAGMENT", "PROVISION_RS_AMMOLITE", "PROVISION_RS_ANCIENT_ARROWHEAD", "PROVISION_RS_ANCIENT_NECKLACE", "PROVISION_RS_COBALT_PETRIFIED_WOOD", "PROVISION_RS_FERTILITY_STATUE", "PROVISION_RS_FLUORITE", "PROVISION_RS_GOLD_SHIELD", "PROVISION_RS_METEORITE", "PROVISION_RS_MOLLYS_POEM", "PROVISION_RS_PANORAMIC_MAP", "PROVISION_RS_SHRUNKEN_HEAD", "PROVISION_RS_TORN_TREASURE_MAP", "PROVISION_RS_VIKING_COMB", "PROVISION_TRINKET_BEAVER_TOOTH", "PROVISION_TRINKET_BISON_HORN", "PROVISION_TRINKET_BUCK_ANTLER", "PROVISION_TRINKET_CAT_EYE", "PROVISION_TRINKET_COUGAR_FANG", "PROVISION_TRINKET_COYOTE_FANG", "PROVISION_TRINKET_CROW_BEAK", "PROVISION_TRINKET_ELK_ANTLER", "PROVISION_TRINKET_FOX_CLAW", "PROVISION_TRINKET_HAWK_TALON", "PROVISION_TRINKET_IGUANA_SCALE", "PROVISION_TRINKET_JAVELINA_TUSK", "PROVISION_TRINKET_LION_PAW", "PROVISION_TRINKET_MOOSE_ANTLER", "PROVISION_TRINKET_OWL_FEATHER", "PROVISION_TRINKET_PANTHER_EYE", "PROVISION_TRINKET_PRONGHORN_ANTLER", "PROVISION_TRINKET_RAM_HORN", "PROVISION_TRINKET_SHARK_TOOTH", "PROVISION_TRINKET_SNOWY_EGRET", "PROVISION_TRINKET_TURTLE_SHELL", "PROVISION_TRINKET_WOLF_HEART" };
    static string Hex(uint h) { return h.ToString("x8"); }

    string ProbeData(int g, int i, uint t)
    {
        int[] sizes = t == (uint)eEventType.InventoryItemPickedUp ? new[] { 5 } : t == (uint)eEventType.PlayerCollectedAmbientPickup ? new[] { 8 } : new[] { 3, 4, 5, 6, 7, 8, 2, 1 };
        foreach (int sz in sizes)
        {
            string d = EventData(g, i, sz);
            if (!d.StartsWith("(no data)") && !d.StartsWith("error")) return "[" + sz + "] " + d;
        }
        return "(no data)";
    }

    readonly List<string> probeRecent = new List<string>(); uint probeNearT; int probeNearAt, probeNearLogged;
    void ProbeTypes(int now)
    {
        for (int g = 0; g < 2; g++)
        {
            int n = RDR2.Native.SCRIPTS.GET_NUMBER_OF_EVENTS(g);
            for (int i = 0; i < n; i++)
            {
                uint t = RDR2.Native.SCRIPTS.GET_EVENT_AT_INDEX(g, i);
                if (Array.IndexOf(PickupEvents, t) >= 0) continue;
                probeRecent.Add((now / 1000) + "s " + Enum.ToObject(typeof(eEventType), t));
                string en = Enum.ToObject(typeof(eEventType), t).ToString();
                if (!(en.StartsWith("Ped") || en.StartsWith("Entity") || en.StartsWith("Damage") || en.Contains("Shocking") || en.StartsWith("Shot") || en.StartsWith("Vehicle") || (en.StartsWith("Network") && en != "NetworkPlayerCollectedPickup") || (en.StartsWith("Item") && en != "ItemPromptInfoRequest")) && (t != probeNearT || now - probeNearAt > 2500))
                {
                    Vector3 pp = Game.Player.Character.Position;
                    string np = NearPin(pp, 32) + NearPin(pp, 34);
                    if (np.Contains("pin") && (np.IndexOf("m") > 0) && probeNearLogged < 400 && (t != probeNearT || now - probeNearAt > 2500))
                    {
                        float dmin = 999f; foreach (var q in pins) if ((q.Cat == 32 || q.Cat == 34) && !done.Contains(q.Id)) { float dx = q.X - pp.X, dy = q.Y - pp.Y; float d = (float)Math.Sqrt(dx * dx + dy * dy); if (d < dmin) dmin = d; }
                        if (dmin < 12f) { probeNearLogged++; probeNearT = t; probeNearAt = now; Log("PROBE near-event " + en + " g" + g + np); }
                    }
                }
                if (probeRecent.Count > 60) probeRecent.RemoveAt(0);
            }
        }
    }
    string RecentEvents(int now)
    {
        var seen = new HashSet<string>(); var sb = new StringBuilder();
        for (int k = probeRecent.Count - 1; k >= 0; k--) { string e = probeRecent[k]; string nm = e.Substring(e.IndexOf(' ') + 1); if (nm.StartsWith("Ped") || nm.StartsWith("Entity") || nm.StartsWith("Damage") || nm.Contains("Shocking") || nm.StartsWith("Shot") || nm.StartsWith("Vehicle")) continue; if (seen.Add(nm)) { sb.Append(e + "; "); if (seen.Count >= 8) break; } }
        return sb.ToString();
    }
    string NearPin(Vector3 pos, int cat)
    {
        Pin best = null; float bd = 9999f;
        foreach (var q in pins) { if (q.Cat != cat) continue; float dx = q.X - pos.X, dy = q.Y - pos.Y, d = (float)Math.Sqrt(dx * dx + dy * dy); if (d < bd) { bd = d; best = q; } }
        return best == null ? "" : " | nearest " + CatNames[cat] + " pin " + best.Name + " [" + best.Id + (done.Contains(best.Id) ? " done" : "") + "] " + bd.ToString("0.0") + "m";
    }

    void ProbeEvents(Ped ped, int now)
    {
        ProbeTypes(now);
        if (probeEvLogged > 1500) return;
        for (int g = 0; g < 2; g++)
        {
            int n = RDR2.Native.SCRIPTS.GET_NUMBER_OF_EVENTS(g);
            for (int i = 0; i < n; i++)
            {
                uint t = RDR2.Native.SCRIPTS.GET_EVENT_AT_INDEX(g, i);
                if (Array.IndexOf(PickupEvents, t) < 0) continue;
                probeEvLogged++;
                Vector3 pos = ped.Position;
                var sb = new StringBuilder("PROBE event " + Enum.ToObject(typeof(eEventType), t) + " g" + g + " words: " + ProbeData(g, i, t));
                sb.Append("| pos " + pos.X.ToString("0.0") + "," + pos.Y.ToString("0.0") + "," + pos.Z.ToString("0.0") + (ped.IsOnFoot ? "" : " (mounted)"));
                foreach (int cat in new[] { 32, 33, 34 })
                {
                    Pin best = null; float bd = 9999f;
                    foreach (var q in pins)
                    {
                        if (q.Cat != cat) continue;
                        float dx = q.X - pos.X, dy = q.Y - pos.Y, d = (float)Math.Sqrt(dx * dx + dy * dy);
                        if (d < bd) { bd = d; best = q; }
                    }
                    if (best != null && bd < 80f) sb.Append(" | " + CatNames[cat] + " " + best.Name + " [" + best.Id + (done.Contains(best.Id) ? " done" : "") + "] " + bd.ToString("0.0") + "m dz " + (best.Z - pos.Z).ToString("0"));
                }
                Log(sb.ToString());
            }
        }
    }

    void ProbeInventory(Ped ped, int now)
    {
        if (now < probeNext) return;
        probeNext = now + 3000;
        try
        {
            bool first = !probeNamesLogged;
            var sbn = first ? new StringBuilder("PROBE names: ") : null;
            foreach (var w in ProbeWeapons)
            {
                uint h = RDR2.Native.MISC.GET_HASH_KEY(w);
                bool valid = RDR2.Native.WEAPON.IS_WEAPON_VALID(h);
                int owned = valid && RDR2.Native.WEAPON.HAS_PED_GOT_WEAPON(ped.Handle, h, 0, false) ? 1 : 0;
                if (first) sbn.Append(w + (valid ? "" : " INVALID") + "; ");
                int old; if (!probeState.TryGetValue(w, out old)) old = -1;
                if (old != owned) { probeState[w] = owned; if (old != -1 || owned == 1) Log("PROBE weapon " + w + " (" + Hex(h) + ") owned " + (old == -1 ? "at start" : old + " -> " + owned + NearPin(ped.Position, 34) + " | recent events: " + RecentEvents(now))); }
            }
            int inv = RDR2.Native.Function.Call<bool>(0x7C7E4AB748EA3B07UL, new RDR2.Native.InputArgument[0]) ? 5 : 1;
            foreach (var it in ProbeItems)
            {
                uint h = RDR2.Native.MISC.GET_HASH_KEY(it);
                int c = RDR2.Native.Function.Call<int>(0xE787F05DFC977BDEUL, new RDR2.Native.InputArgument[] { inv, unchecked((int)h), false });
                if (first) sbn.Append(it + "=" + c + "; ");
                int old; if (!probeState.TryGetValue(it, out old)) old = -1;
                if (old != c) { probeState[it] = c; if (old != -1 || c != 0) Log("PROBE item " + it + " (" + Hex(h) + ") satchel " + (old == -1 ? "at start " + c : old + " -> " + c + NearPin(ped.Position, 32))); }
            }
            if (first) { Log(sbn.ToString()); probeNamesLogged = true; }
        }
        catch (Exception ex) { Log("PROBE error " + ex.Message); probeNext = now + 60000; }
    }

    // ---------- Points of Interest: the journal ----------
    // Arthur's journal gets an entry for every discovered place. The raw native _JOURNAL_GET_ENTRY_AT_INDEX(index) returns a stable 32-bit id per entry
    // (the API wrapper loses it), and new entries show up as new ids. Like the bones, the id -> Point of Interest pin pairs are LEARNED: when exactly one
    // new id appears while you stand at a Point of Interest pin, the pair is saved to journal_learned.txt. At load every learned id found in your journal
    // marks its pin (Auto Eraser) and Auto Unmark can clear learned pins whose id is not in this save's journal.
    const ulong JournalAtIndex = 0x3D16ABD7A1FD8C96UL;
    readonly Dictionary<uint, string> journalPairs = new Dictionary<uint, string>();   // journal entry id -> pin id
    readonly HashSet<uint> jIds = new HashSet<uint>();                                  // ids in the journal after the last finished scan
    HashSet<uint> jScan; int jScanPos, jScanCount, jCount = -1, jNext; bool jReady, jScanInitial; Vector3 jRisePos;
    string JournalFile() { return Path.Combine(dir, "journal_learned.txt"); }
    void LoadJournalPairs()
    {
        try
        {
            if (!File.Exists(JournalFile())) return;
            foreach (var l in File.ReadAllLines(JournalFile()))
            {
                var a = l.Split(';'); uint h;
                if (a.Length >= 2 && uint.TryParse(a[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h)) journalPairs[h] = a[1].Trim();
            }
            Log("Learned journal pairs loaded: " + journalPairs.Count);
        }
        catch (Exception e) { Log("Journal file error: " + e.Message); }
    }
    void SaveJournalPairs()
    {
        try
        {
            var lines = new List<string>();
            foreach (var kv in journalPairs) lines.Add(kv.Key.ToString("x") + ";" + kv.Value);
            File.WriteAllLines(JournalFile(), lines.ToArray());
        }
        catch (Exception e) { Log("Journal file write error: " + e.Message); }
    }
    Pin PinById(string id) { return pins.Find(delegate (Pin q) { return q.Id == id; }); }

    void StartJournalScan(int count, bool initial)
    {
        jScan = new HashSet<uint>(); jScanPos = 0; jScanCount = count; jScanInitial = initial;
    }

    void PollJournal(int now, Ped ped)
    {
        try
        {
            if (jScan != null)   // scanning: 15 reads per frame (never hundreds in one frame)
            {
                for (int k = 0; k < 15 && jScanPos < jScanCount; k++, jScanPos++)
                    jScan.Add((uint)RDR2.Native.Function.Call<int>(JournalAtIndex, new RDR2.Native.InputArgument[] { jScanPos }));
                if (jScanPos >= jScanCount) FinishJournalScan(now);
                return;
            }
            if (now < jNext) return;
            jNext = now + 1000;
            int c = (int)RDR2.Native.HUD._JOURNAL_GET_ENTRY_COUNT();
            if (c <= 0 || c > 5000) return;
            if (jCount < 0) { if (now < 22000) return; jCount = c; StartJournalScan(c, true); return; }
            if (c == jCount) return;
            int old = jCount; jCount = c; jRisePos = ped.Position;
            if (c < old) Log("Journal: count dropped " + old + " -> " + c);
            StartJournalScan(c, false);
        }
        catch (Exception ex) { jNext = now + 600000; jScan = null; Log("Journal error: " + ex.Message); }
    }

    void FinishJournalScan(int now)
    {
        var set = jScan; jScan = null;
        if (jScanInitial)
        {
            jIds.Clear(); foreach (var id in set) jIds.Add(id); jReady = true;
            int marked = 0, known = 0;
            foreach (var kv in journalPairs)
            {
                if (!set.Contains(kv.Key)) continue;
                known++;
                Pin pin = PinById(kv.Value);
                if (catchUp && pin != null && Eligible(pin)) { MarkDoneQuiet(pin, "eraser-journal"); marked++; }
            }
            int poi = 0; foreach (var q in pins) if (q.Cat == 20) poi++;
            Log("Journal: " + set.Count + " entries; eraser marked " + marked + " places (" + known + " of your entries are known places; " + journalPairs.Count + " of " + poi + " pairs learned)");
            var notes = new List<string>(); string bt = BatchText(); if (bt != null) notes.Add(bt);
            if (eraserReverse != "off") { reverseNotes.Clear(); bool b = false, r = false; ReverseJournal(ref b, ref r); if (r) reverseNotes.Add("Turn on 'Clean Up' in the F11 panel to clear them"); notes.AddRange(reverseNotes); reverseNotes.Clear(); }
            ShowNotes(notes, now);
            return;
        }
        var fresh = new List<uint>(); foreach (var id in set) if (!jIds.Contains(id)) fresh.Add(id);
        jIds.Clear(); foreach (var id in set) jIds.Add(id);
        if (fresh.Count == 0) { Log("Journal: count changed but no new entry id"); return; }
        // an id we already know the place of: mark exactly that pin
        bool handled = false;
        foreach (var id in fresh)
        {
            string pid; if (!journalPairs.TryGetValue(id, out pid)) continue;
            Pin kp = PinById(pid); handled = true;
            if (master && kp != null && Eligible(kp) && journalAuto) MarkDone(kp, "journal-discovery");
        }
        if (handled) return;
        Pin near = Nearest(jRisePos, journalRadius, journalRadius, delegate (Pin q) { return q.Cat == 20 && Array.IndexOf(PlaceName, q.Name) < 0; });
        if (near == null) { Log("Journal: " + fresh.Count + " new entr" + (fresh.Count == 1 ? "y" : "ies") + " but no Point of Interest pin within " + journalRadius + " m (at " + jRisePos.X.ToString("0") + "," + jRisePos.Y.ToString("0") + ")"); return; }
        if (fresh.Count == 1)
        {
            journalPairs[fresh[0]] = near.Id; SaveJournalPairs();
            int poi = 0; foreach (var q in pins) if (q.Cat == 20) poi++;
            Log("Learn: journal entry " + fresh[0].ToString("x8") + " = pin " + near.Id + " " + near.Name + " [" + journalPairs.Count + " of " + poi + " known]");
            if (notify) { toast = "Place learned: " + near.Name + " (" + journalPairs.Count + " of " + poi + ")"; toastUntil = now + ToastMs; toastHint = false; toastExtra = null; }
        }
        else Log("Journal: " + fresh.Count + " new entries at once near " + near.Name + " - not learned (need exactly one)");
        if (master && journalAuto && Eligible(near)) MarkDone(near, "journal-discovery");
    }

    // Auto Unmark for places: a learned pin that is marked done although its journal entry is not in this save's journal.
    void ReverseJournal(ref bool anyBad, ref bool anyReport)
    {
        if (!jReady || journalPairs.Count == 0) return;
        var bad = new List<Pin>();
        foreach (var kv in journalPairs) { if (jIds.Contains(kv.Key)) continue; Pin q = PinById(kv.Value); if (q != null && IsDone(q) && !bad.Contains(q)) bad.Add(q); }
        // a pin with several learned ids counts as found if ANY of its ids is in the journal
        bad.RemoveAll(delegate (Pin q) { foreach (var kv in journalPairs) if (kv.Value == q.Id && jIds.Contains(kv.Key)) return true; return false; });
        if (bad.Count == 0) return;
        anyBad = true;
        foreach (var q in bad) Log("Clean Up: " + q.Name + " (" + q.Id + ") is marked done but its journal entry is NOT in this save");
        if (reverseUnmark && unmarkCat[4])
        {
            foreach (var q in bad) UnmarkPin(q, "auto-unmark-place");
            reverseNotes.Add("Unmarked " + bad.Count + " place" + (bad.Count == 1 ? "" : "s") + " not found in this save");
        }
        else { anyReport = true; reverseNotes.Add(bad.Count + " place pin" + (bad.Count == 1 ? "" : "s") + " completed on the map but not in this save"); }
    }

    static string NormName(string n) { return n.Replace("\\", "").Replace("\"", ""); }

    // ---------- collectable counters (cigarette cards, bones, dreamcatchers, carvings) ----------
    // The game keeps "found" counters per collectable category. A counter that rises while the player stands near an unmarked pin of
    // that kind marks the pin even if no pickup event fired; a category that is 100% found is marked in full at load.
    class CollCat { public string Name; public uint Hash; public int PinCat, Prev = -1, Total; public string[] Names; public uint[] Items, Subs; public bool[] Fnd; public Dictionary<int, Pin> Map; public string Label; }
    // The game's item order for Legendary Fish equals the challenge list order (checked against the in-game list and the found items).
    // Northern Pike is not in that list, so its pin stays manual.
    static readonly string[] FishOrder = { "Bullhead Catfish", "Chain Pickerel", "Lake Sturgeon", "Largemouth Bass", "Longnose Gar", "Muskie", "Perch",
        "Redfin Pickerel", "Rock Bass", "Smallmouth Bass", "Sockeye Salmon", "Steelhead Trout", "Bluegill" };
    static string[][] BuildCollGuess()
    {
        var res = new List<string[]>();
        string[] pre = { "", "COLLECTABLE_", "COLLECTABLE_CATEGORY_", "CATEGORY_", "COLLECTABLES_", "COLLECTION_" };
        Action<string, string[]> add = delegate (string cat, string[] bases)
        {
            var l = new List<string> { cat };
            foreach (var b in bases) foreach (var p in pre) l.Add(p + b);
            res.Add(l.ToArray());
        };
        add("11", new[] { "CIGARETTE_CARDS", "CIGARETTE_CARD" });
        add("12", new[] { "DINOSAUR_BONES", "DINOSAUR_BONE", "DINO_BONES", "DINO_BONE", "DINOBONES", "DINOBONE", "BONES", "BONE", "DINOSAUR_BONE_COLLECTABLE", "DINOSAUR_SKELETON", "DINOSAUR_SKELETONS", "DINOSAURS", "DINOSAUR", "FOSSILS", "FOSSIL", "SKELETON_BONES", "OLD_BONES", "BONES_DINOSAUR" });
        add("22", new[] { "ROCK_CARVINGS", "ROCK_CARVING" });
        add("19", new[] { "LEGENDARY_FISH", "LEGENDARY_FISHES", "LEGENDARY_FISH_CAUGHT", "LEGENDARY_FISHING" });
        return res.ToArray();
    }
    static readonly string[][] CollGuess = BuildCollGuess();
    static readonly string[][] CollGuessOld = {
        new[] { "11", "CIGARETTE_CARD", "CIGARETTE_CARDS", "COLLECTABLE_CIGARETTE_CARD", "COLLECTABLE_CATEGORY_CIGARETTE_CARD", "COLLECTABLE_CATEGORY_CIGARETTE_CARDS" },
        new[] { "12", "DINOSAUR_BONE", "DINOSAUR_BONES", "COLLECTABLE_DINOSAUR_BONE", "COLLECTABLE_CATEGORY_DINOSAUR_BONE", "COLLECTABLE_CATEGORY_DINOSAUR_BONES" },
        new[] { "13", "DREAMCATCHER", "DREAMCATCHERS", "COLLECTABLE_DREAMCATCHER", "COLLECTABLE_CATEGORY_DREAMCATCHER", "COLLECTABLE_CATEGORY_DREAMCATCHERS" },
        new[] { "22", "ROCK_CARVING", "ROCK_CARVINGS", "COLLECTABLE_ROCK_CARVING", "COLLECTABLE_CATEGORY_ROCK_CARVING", "COLLECTABLE_CATEGORY_ROCK_CARVINGS" } };
    readonly List<CollCat> collCats = new List<CollCat>();
    bool collProbed; int collNext;

    void PollCollectables(int now, Ped ped)
    {
        try
        {
            if (!collProbed)
            {
                collProbed = true;
                foreach (var g in CollGuess)
                    for (int k = 1; k < g.Length; k++)
                    {
                        uint h = RDR2.Native.MISC.GET_HASH_KEY(g[k]);
                        if (k == g.Length - 1 && g[0] == "13") { int tn = RDR2.Native.COLLECTION._COLLECTABLE_CATEGORY_GET_NUM_COLLECTABLES(13u, 0); if (tn > 0) Log("Collectable probe: raw category index 13 -> total=" + tn); }
                        int total = RDR2.Native.COLLECTION._COLLECTABLE_CATEGORY_GET_NUM_COLLECTABLES(h, 0);
                        int found = RDR2.Native.COLLECTION._COLLECTABLE_CATEGORY_GET_NUM_FOUND(h, 0);
                        if (total <= 0) { if (k == g.Length - 1) Log("Collectable probe: pin category " + g[0] + " - none of " + (g.Length - 1) + " guessed names matched"); continue; }
                        var cc = new CollCat { Name = g[k], Hash = h, PinCat = int.Parse(g[0]), Total = total, Prev = found };
                        if (g[0] == "19") cc.Names = FishOrder;
                        collCats.Add(cc);
                        if (cc.PinCat == 11 || cc.PinCat == 12 || cc.PinCat == 19 || cc.PinCat == 22) { LoadItems(cc); BuildMap(cc); }
                        break;
                    }
                CatchUpCollectables();
                CatchUpRecords();
                if (eraserReverse != "off") ReverseAll(false);
                string bt = BatchText();
                var notes = new List<string>(); if (bt != null) notes.Add(bt); notes.AddRange(reverseNotes); reverseNotes.Clear();
                ShowNotes(notes, now);
                Log("Collectable probe done: " + collCats.Count + " categories resolved");
            }
            if (now < collNext || collCats.Count == 0) return;
            collNext = now + 1000;
            foreach (var c in collCats)
            {
                int found = RDR2.Native.COLLECTION._COLLECTABLE_CATEGORY_GET_NUM_FOUND(c.Hash, 0);
                if (!master) { if (found > c.Prev) LogFlipped(c, ped); c.Prev = found; continue; }
                if (found > c.Prev && c.Names != null)
                {
                    // fish are sent by mail far from their pin, so identify the item that changed instead of using distance
                    for (int i = 0; i < c.Names.Length; i++)
                    {
                        uint ih = RDR2.Native.COLLECTION._COLLECTABLE_GET_COLLECTABLE_ITEM_HASH(i, c.Hash, 0);
                        if (ih == 0 || RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(ih) <= 0) continue;
                        string want = "Legendary " + c.Names[i];
                        Pin pn = pins.Find(delegate (Pin q) { return q.Cat == c.PinCat && q.Name == want; });
                        if (pn != null && Eligible(pn)) MarkDone(pn, "collectable-item");
                    }
                }
                else if (found > c.Prev)
                {
                    int pc = c.PinCat;
                    var flipped = LogFlipped(c, ped);
                    Pin pin = null;
                    if (pc == 11) foreach (int fi in flipped) { Pin cp = CardPin(c, fi); if (cp != null && Eligible(cp)) { pin = cp; break; } }
                    if (pc == 12) foreach (int fi in flipped) { Pin bp = BonePin(c, fi); if (bp != null && Eligible(bp) && Dist2D(bp, ped.Position) <= BoneLearnRange) { pin = bp; break; } }
                    if (pin == null && pc == 22 && c.Map != null) foreach (int fi in flipped) { Pin mp; if (c.Map.TryGetValue(fi, out mp) && Eligible(mp)) { pin = mp; break; } }   // the exact pin of the carving that was just found
                    if (pin == null) pin = Nearest(ped.Position, pc == 22 ? Math.Max(collectRadius, carvingRadius) : collectRadius, vertical, delegate (Pin q) { return q.Cat == pc && Eligible(q); });
                    if (pin != null) MarkDone(pin, "collectable-count");
                    else Log("Collectable " + c.Name + " rose to " + found + " but no unmarked pin within " + collectRadius + " m");
                }
                c.Prev = found;
            }
        }
        catch (Exception ex) { Log("Collectable poll error: " + ex.Message); collNext = now + 30000; }
    }

    // ---------- Catch Up: mark what this save has already done ----------
    void CatchUpCollectables()
    {
        if (!catchUp) return;
        foreach (var c in collCats)
        {
            int found = RDR2.Native.COLLECTION._COLLECTABLE_CATEGORY_GET_NUM_FOUND(c.Hash, 0);
            if (c.Items != null) LoadItems(c);
            if (found >= c.Total) { foreach (var pin in pins) if (pin.Cat == c.PinCat && Eligible(pin)) MarkDoneQuiet(pin, "collectable-complete"); continue; }
            Log("Collectable " + c.Name + ": " + found + " of " + c.Total + " found - catching up per item");
            if (c.PinCat == 11) CatchUpCards(c); else if (c.PinCat == 12) CatchUpBones(c); else CatchUpItems(c.Name, c.Hash, c.PinCat, c.Total, c.Names);
        }
    }

    void CatchUpJournal()
    {
        if (!catchUp || !jReady) return;
        foreach (var kv in journalPairs) { if (!jIds.Contains(kv.Key)) continue; Pin pin = PinById(kv.Value); if (pin != null && Eligible(pin)) MarkDoneQuiet(pin, "eraser-journal"); }
    }

    void RunCatchUpNow()
    {
        if (!recordsReady) return;   // not loaded yet: it runs by itself in a few seconds
        CatchUpCollectables(); CatchUpRecords(); CatchUpJournal();
        string bt = BatchText();
        if (bt != null) ShowNotes(new List<string> { bt }, Game.GameTime);
    }

    // ---------- Auto Eraser: learning log ----------
    // LogFlipped (called when a found counter rises) records which item index flipped next to which pin: ground truth for the mapping.
    void LoadItems(CollCat c)
    {
        c.Items = new uint[c.Total]; c.Fnd = new bool[c.Total]; c.Subs = new uint[c.Total];
        for (int i = 0; i < c.Total; i++)
        {
            c.Items[i] = RDR2.Native.COLLECTION._COLLECTABLE_GET_COLLECTABLE_ITEM_HASH(i, c.Hash, 0);
            c.Fnd[i] = c.Items[i] != 0 && RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(c.Items[i]) > 0;
            if (c.PinCat == 11 && c.Items[i] != 0) c.Subs[i] = RDR2.Native.COLLECTION._COLLECTABLE_GET_SUBCATEGORY(c.Items[i]);
        }
    }

    List<int> LogFlipped(CollCat c, Ped ped)
    {
        var flipped = new List<int>();
        if (c.Items == null) return flipped;
        Vector3 pp = ped.Position;
        for (int i = 0; i < c.Items.Length; i++)
        {
            if (c.Items[i] == 0) continue;
            bool f = RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(c.Items[i]) > 0;
            if (f && !c.Fnd[i])
            {
                Pin near = null; float bd = float.MaxValue;
                foreach (var q in pins) if (q.Cat == c.PinCat) { float dx = q.X - pp.X, dy = q.Y - pp.Y, d = dx * dx + dy * dy; if (d < bd) { bd = d; near = q; } }
                flipped.Add(i);
                int listPos = near == null ? -1 : pins.FindAll(delegate (Pin q) { return q.Cat == c.PinCat; }).IndexOf(near);
                Log("Learn: " + c.Name + " item index " + i + " (" + c.Items[i].ToString("x") + ", sub " + RDR2.Native.COLLECTION._COLLECTABLE_GET_SUBCATEGORY(c.Items[i]).ToString("x") + ") just found; nearest pin "
                    + (near == null ? "none" : near.Name + " (" + near.Id + ") at " + Math.Sqrt(bd).ToString("0.0") + " m, position " + listPos + " in the pin list")
                    + (c.PinCat == 11 ? "; mapped pin: " + (CardPin(c, i) == null ? "none" : CardPin(c, i).Name) : "")
                    + (c.PinCat == 12 ? BoneCheck(c, i, pp, near, near == null ? 0 : (float)Math.Sqrt(bd)) : ""));
            }
            c.Fnd[i] = f;
        }
        return flipped;
    }

    // ---------- Auto Eraser: cigarette cards ----------
    // The game groups the 144 cards into 12 subcategories (one per set, 12 cards each, items in card order: position in the set + 1 = card number).
    // Subcategory -> set name was established from the user's Collections page and 4 pickups (see the Learn log lines).
    static readonly Dictionary<uint, string> CardSets = new Dictionary<uint, string> {
        { 0x5f37e7bb, "Famous Gunslingers and Outlaws" }, { 0x6510ded3, "Artists, Writers and Poets" }, { 0xe6fa5896, "Vistas, Scenery and Cities of America" },
        { 0xe9685332, "Fairest Flowers and Gems of Beauty" }, { 0xaed0794d, "Flora of North America" }, { 0x6347ef79, "Stars of the Stage" },
        { 0x0da0e155, "Fauna of North America" }, { 0x5a111ab9, "Marvels of Travel and Locomotion" }, { 0xd3df24dd, "World Champions" },
        { 0x22f17704, "Amazing Inventions" }, { 0xef63eddb, "Breeds of Horses" }, { 0xf0449d2c, "Prominent Americans" } };
    Dictionary<string, Pin> cardPins;
    static string CardKey(string s) { return s.Replace("\u2019s", "").Replace("'s", "").ToLowerInvariant(); }   // pin data has both "World Champions" and "World's Champions"

    Pin CardPin(CollCat c, int idx)
    {
        if (c.Subs == null || idx < 0 || idx >= c.Subs.Length || c.Subs[idx] == 0) return null;
        string set; if (!CardSets.TryGetValue(c.Subs[idx], out set)) return null;
        int pos = 0; for (int j = 0; j < idx; j++) if (c.Subs[j] == c.Subs[idx]) pos++;
        if (cardPins == null) { cardPins = new Dictionary<string, Pin>(); foreach (var q in pins) if (q.Cat == 11) cardPins[CardKey(q.Name)] = q; }
        Pin pin; return cardPins.TryGetValue(CardKey(set + " - Card " + (pos + 1)), out pin) ? pin : null;
    }

    // Auto Unmark (reverse eraser): a pin that is marked done although the game says its collectable is NOT found in this save.
    // It only looks at pins whose game item is known EXACTLY (CollCat.Map: item index -> pin, built by BuildMap):
    //   cigarette cards (set + card number), dinosaur bones (learned table), rock carvings (placement coordinates, mutual match), legendary fish (challenge order;
    //   Northern Pike is not in the game's list, so its pin is never touched). Dreamcatchers, bounty posters and hunting requests are checked separately (ReverseRecords). Anything else (legendary animals, ...) is never touched.
    // ini eraserReverse = off | report (default) | unmark; the F11 panel row "Clean Up" switches report <-> unmark (saved in the state file).
    // Caution: the map mod's done list is shared by every save, so on a different / fresh save this flags marks made on another one.
    bool reverseUnmark; readonly List<string> reverseNotes = new List<string>();

    void BuildMap(CollCat c)
    {
        var map = new Dictionary<int, Pin>();
        if (c.PinCat == 11) { c.Label = "card"; for (int i = 0; i < c.Total; i++) { Pin q = CardPin(c, i); if (q != null) map[i] = q; } }
        else if (c.PinCat == 12) { c.Label = "bone"; for (int i = 0; i < c.Total; i++) { Pin q = BonePin(c, i); if (q != null) map[i] = q; } }
        else if (c.PinCat == 19 && c.Names != null)
        {
            c.Label = "legendary fish";
            for (int i = 0; i < c.Names.Length && i < c.Total; i++) { string want = "Legendary " + c.Names[i]; Pin q = pins.Find(delegate (Pin x) { return x.Cat == 19 && x.Name == want; }); if (q != null) map[i] = q; }
        }
        else if (c.PinCat == 22)
        {
            c.Label = "rock carving";
            var locs = new List<Vector3>(); for (int i = 0; i < c.Total; i++) locs.Add(c.Items[i] == 0 ? default(Vector3) : RDR2.Native.COLLECTION._COLLECTABLE_GET_PLACEMENT_LOCATION(c.Items[i]));
            var cp = pins.FindAll(delegate (Pin x) { return x.Cat == 22; });
            for (int i = 0; i < c.Total; i++)
            {
                Vector3 l = locs[i]; if (Math.Abs(l.X) + Math.Abs(l.Y) < 0.01f) continue;
                Pin best = null; float bd = float.MaxValue;
                foreach (var q in cp) { float dx = q.X - l.X, dy = q.Y - l.Y, d = dx * dx + dy * dy; if (d < bd) { bd = d; best = q; } }
                if (best == null || bd > carvingRadius * carvingRadius) continue;
                bool mutual = true;
                for (int j = 0; j < c.Total && mutual; j++) { if (j == i) continue; float dx = best.X - locs[j].X, dy = best.Y - locs[j].Y; if (dx * dx + dy * dy < bd) mutual = false; }
                if (mutual) map[i] = best;
            }
        }
        if (map.Count > 0) { c.Map = map; Log("Clean Up: " + map.Count + " " + c.Label + " pins can be verified exactly"); }
    }

    void ReverseAll(bool verbose)
    {
        bool anyBad = false, anyReport = false;
        foreach (var c in collCats)
        {
            if (c.Map == null || c.Items == null) continue;
            var foundIds = new HashSet<string>();
            foreach (var kv in c.Map) if (c.Items[kv.Key] != 0 && RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(c.Items[kv.Key]) > 0) foundIds.Add(kv.Value.Id);
            var bad = new List<Pin>(); var seen = new HashSet<string>();
            foreach (var kv in c.Map) if (seen.Add(kv.Value.Id) && IsDone(kv.Value) && !foundIds.Contains(kv.Value.Id)) bad.Add(kv.Value);
            if (bad.Count == 0) continue;
            anyBad = true;
            foreach (var q in bad) Log("Clean Up: " + q.Name + " (" + q.Id + ") is marked done but NOT found in this save");
            int ui = UnmarkIdx(c.PinCat);
            if (reverseUnmark && ui >= 0 && unmarkCat[ui])
            {
                foreach (var q in bad) UnmarkPin(q, "auto-unmark-" + c.Label);
                reverseNotes.Add("Unmarked " + bad.Count + " " + c.Label + (bad.Count == 1 ? "" : "s") + " not found in this save");
            }
            else { anyReport = true; reverseNotes.Add(bad.Count + " " + c.Label + " pin" + (bad.Count == 1 ? "" : "s") + " completed on the map but not in this save"); }
        }
        ReverseRecords(ref anyBad, ref anyReport);
        ReverseJournal(ref anyBad, ref anyReport);
        if (anyReport) reverseNotes.Add("Switch on 'Clean Up' in the F11 menu to clear them");
        if (!anyBad) { Log("Clean Up: every done pin we can verify is found in this save"); if (verbose) reverseNotes.Add("Every done pin we can verify is found in this save"); }
    }

    // Everything the automation does in bulk (catch up, clean up, spoiler proof) goes into the report (F7) and is announced by ONE short toast.
    void ShowNotes(List<string> notes, int now)
    {
        if (notes.Count == 0) return;
        foreach (var n in notes) foreach (var line in n.Split('\n')) AddReport(line);
        if (!notify) return;
        var parts = new List<string>();
        if (batchM > 0) parts.Add("Marked " + batchM);
        if (batchU > 0) parts.Add((batchM > 0 ? "unmarked " : "Unmarked ") + batchU);
        toast = parts.Count > 0 ? string.Join(", ", parts.ToArray()) + " markers. Press " + reportKey + " for the report" : "Report updated. Press " + reportKey + " to read it";
        toastExtra = null; toastUntil = now + ToastMs + 3000; toastHint = false;
        batchEnd = now + 20000;   // anything else that finishes within 20 s joins this same count
    }

    void RunReverseNow()
    {
        if (collCats.Count == 0) return;
        reverseNotes.Clear(); ReverseAll(true);
        ShowNotes(reverseNotes, Game.GameTime); reverseNotes.Clear();
    }

    int CatchUpCards(CollCat c)
    {
        int marked = 0, unmapped = 0;
        for (int i = 0; i < c.Total; i++)
        {
            if (!c.Fnd[i]) continue;
            Pin pin = CardPin(c, i);
            if (pin == null) { unmapped++; Log("Eraser: card index " + i + " (sub " + c.Subs[i].ToString("x") + ") has no pin mapping, skipped"); continue; }
            if (Eligible(pin)) { MarkDoneQuiet(pin, "eraser-card"); marked++; }
        }
        Log("Eraser cards: " + marked + " newly marked, " + unmapped + " unmapped");
        return marked;
    }

    // ---------- Auto Eraser: dinosaur bones ----------
    // The game gives bones no set and no location, and its item order is NOT the pin-list order (tested). So the item -> pin pairs are learned from real
    // pickups: when the bone counter rises, the item that flipped is paired with the nearest bone pin (must be within BoneLearnRange) and saved to
    // bones_learned.txt as "itemHash;pinId". At load every found bone that has a saved pair is marked.
    const float BoneLearnRange = 15f;
    readonly Dictionary<uint, string> boneLearned = new Dictionary<uint, string>();
    // Item hash -> pin id, learned from real pickups on a fresh save (all 30 confirmed by real pickups). bones_learned.txt can add to / override these.
    static readonly Dictionary<uint, string> BoneSeed = new Dictionary<uint, string> {
        { 0x460f2e84, "AC66BE" }, // item 0
        { 0x32f18849, "B6FA1D" }, // item 1
        { 0x69abf5bd, "6FFA02" }, // item 2
        { 0xcadcb81d, "1C45B9" }, // item 3
        { 0xbc5d1b1e, "4A1597" }, // item 4
        { 0xcfb441cc, "2735E0" }, // item 5
        { 0x04fbac5a, "209E86" }, // item 6
        { 0x858b2d83, "73107F" }, // item 7
        { 0x734d8908, "DB4F22" }, // item 8
        { 0xaa78f75e, "A294B8" }, // item 9: confirmed by a pickup (3.5 m)
        { 0x1d515df1, "8F9E76" }, // item 10
        { 0xbfb8a2b5, "FA1053" }, // item 11
        { 0xaeea0118, "05F117" }, // item 12
        { 0xe4676c12, "1752D8" }, // item 13
        { 0xd335c9af, "7C2BB4" }, // item 14
        { 0x8a5737fb, "BFE528" }, // item 15
        { 0x768c9066, "C94AA5" }, // item 16
        { 0xad5bfe04, "A03187" }, // item 17
        { 0x9c165b79, "E9BFFA" }, // item 18
        { 0x35c30ec8, "FEF1FD" }, // item 19
        { 0x7e547ce6, "A6321C" }, // item 20
        { 0x6c07d84d, "0E88E4" }, // item 21
        { 0x2f84df44, "79362C" }, // item 22
        { 0x1bf43823, "441B58" }, // item 23
        { 0x5307a649, "4AE6BB" }, // item 24
        { 0x4190035a, "24EA0F" }, // item 25
        { 0xe73f4eba, "FBD9E1" }, // item 26
        { 0xd4e8aa0d, "7CA19B" }, // item 27
        { 0x0c0b9852, "A0D337" }, // item 28
        { 0xfaca75d0, "6CBE9C" }, // item 29
    };
    string BoneFile() { return Path.Combine(dir, "bones_learned.txt"); }
    void LoadBoneLearned()
    {
        try
        {
            foreach (var kv in BoneSeed) boneLearned[kv.Key] = kv.Value;
            if (!File.Exists(BoneFile())) return;
            foreach (var l in File.ReadAllLines(BoneFile()))
            {
                var a = l.Split(';'); uint h;
                if (a.Length >= 2 && uint.TryParse(a[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h)) boneLearned[h] = a[1].Trim();
            }
            Log("Learned bone pairs loaded: " + boneLearned.Count);
        }
        catch (Exception e) { Log("Bone file error: " + e.Message); }
    }
    void SaveBoneLearned()
    {
        try
        {
            var lines = new List<string>();
            foreach (var kv in boneLearned) lines.Add(kv.Key.ToString("x") + ";" + kv.Value);
            File.WriteAllLines(BoneFile(), lines.ToArray());
        }
        catch (Exception e) { Log("Bone file write error: " + e.Message); }
    }
    Pin BonePin(CollCat c, int idx)
    {
        string id; if (idx < 0 || idx >= c.Items.Length || !boneLearned.TryGetValue(c.Items[idx], out id)) return null;
        return pins.Find(delegate (Pin q) { return q.Id == id; });
    }
    static float Dist2D(Pin q, Vector3 p) { float dx = q.X - p.X, dy = q.Y - p.Y; return (float)Math.Sqrt(dx * dx + dy * dy); }
    string BoneCheck(CollCat c, int idx, Vector3 pp, Pin near, float dist)
    {
        if (near == null || dist > BoneLearnRange) return "; NOT learned (nearest bone pin " + (near == null ? "none" : dist.ToString("0") + " m away") + ")";
        string old; bool had = boneLearned.TryGetValue(c.Items[idx], out old);
        boneLearned[c.Items[idx]] = near.Id; SaveBoneLearned();
        if (notify) { toast = "Bone learned: " + boneLearned.Count + " of " + c.Total; toastUntil = Game.GameTime + 3500; toastHint = false; }
        return "; LEARNED item " + idx + " = pin " + near.Id + (had && old != near.Id ? " (replaced " + old + ")" : "") + " [" + boneLearned.Count + " of " + c.Total + " known]";
    }
    int CatchUpBones(CollCat c)
    {
        int found = 0, marked = 0, unmapped = 0;
        for (int i = 0; i < c.Total; i++)
        {
            if (!c.Fnd[i]) continue;
            found++;
            Pin pin = BonePin(c, i);
            if (pin == null) { unmapped++; continue; }
            if (Eligible(pin)) { MarkDoneQuiet(pin, "eraser-bone"); marked++; }
        }
        Log("Eraser bones: " + marked + " newly marked of " + found + " found; " + unmapped + " found but not learned yet; " + boneLearned.Count + " of " + c.Total + " pairs known");
        return marked;
    }

    // Per-item catch-up: the game can list every collectable in a category (hash, found count, placement coordinates). For each item that is
    // already found we match its coordinates to the nearest pin of that category and mark it. A match must be close (catchupRadius) and
    // mutual (the pin's nearest item is that same item), otherwise it is only logged - nothing is guessed.
    int CatchUpItems(string name, uint cat, int pinCat, int total, string[] names)
    {
        int marked = 0, unmatched = 0, ambiguous = 0, noLoc = 0;
        var hs = new List<uint>(); var locs = new List<Vector3>(); var fnd = new List<bool>();
        for (int i = 0; i < total; i++)
        {
            uint h = RDR2.Native.COLLECTION._COLLECTABLE_GET_COLLECTABLE_ITEM_HASH(i, cat, 0);
            if (h == 0) continue;
            hs.Add(h); fnd.Add(RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(h) > 0); locs.Add(RDR2.Native.COLLECTION._COLLECTABLE_GET_PLACEMENT_LOCATION(h));
        }
        var cp = pins.FindAll(delegate (Pin q) { return q.Cat == pinCat; });
        { var fi = new StringBuilder(); for (int i = 0; i < hs.Count; i++) if (fnd[i]) fi.Append(i).Append(':').Append(hs[i].ToString("x")).Append(' ');
          Log("Catch-up " + name + " found item indices: " + fi);
          var ti = new StringBuilder(); for (int i = 0; i < hs.Count; i++) if (RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_TURNED_IN(hs[i]) > 0) ti.Append(i).Append(' ');
          Log("Catch-up " + name + " turned-in item indices: " + ti + "(category turned-in count " + RDR2.Native.COLLECTION._COLLECTABLE_CATEGORY_GET_NUM_TURNED_IN(cat, 0) + ")"); }
        Log("Catch-up " + name + ": listed " + hs.Count + " of " + total + " items, " + fnd.FindAll(delegate (bool b) { return b; }).Count + " found");
        if (names != null)
            for (int i = 0; i < hs.Count && i < names.Length; i++)
            {
                if (!fnd[i]) continue;
                string want = "Legendary " + names[i];
                Pin pn = cp.Find(delegate (Pin q) { return q.Name == want; });
                if (pn != null && Eligible(pn)) { MarkDoneQuiet(pn, "catch-up-" + name + "-by-name"); marked++; }
            }
        for (int i = 0; i < hs.Count; i++)
        {
            Vector3 l = locs[i];
            if (Math.Abs(l.X) + Math.Abs(l.Y) < 0.01f) { if (fnd[i]) noLoc++; continue; }
            if (hs.Count > 0 && i < 3) Log("Catch-up " + name + " item " + hs[i].ToString("x") + " found=" + fnd[i] + " at " + l.X.ToString("0.0") + "," + l.Y.ToString("0.0"));
            if (!fnd[i]) continue;
            Pin best = null; float bd = float.MaxValue;
            foreach (var pin in cp) { float dx = pin.X - l.X, dy = pin.Y - l.Y, d = dx * dx + dy * dy; if (d < bd) { bd = d; best = pin; } }
            float reach = pinCat == 22 ? Math.Max(catchupRadius, carvingRadius) : catchupRadius;
            if (best == null || bd > reach * reach) { unmatched++; Log("Catch-up " + name + ": found item at " + l.X.ToString("0.0") + "," + l.Y.ToString("0.0") + " has no pin within " + reach + " m"); continue; }
            // mutual check: no other item is closer to this pin
            bool mutual = true;
            for (int j = 0; j < hs.Count; j++)
            {
                if (j == i) continue;
                float dx = best.X - locs[j].X, dy = best.Y - locs[j].Y;
                if (dx * dx + dy * dy < bd) { mutual = false; break; }
            }
            if (!mutual) { ambiguous++; Log("Catch-up " + name + ": ambiguous match for " + best.Name + " (" + best.Id + "), skipped"); continue; }
            if (Eligible(best)) { MarkDoneQuiet(best, "catch-up-" + name); marked++; }
        }
        Log("Catch-up " + name + ": marked " + marked + ", unmatched " + unmatched + ", ambiguous " + ambiguous + ", no location " + noLoc);
        return marked;
    }

    // Dreamcatcher prop models (the game's names; the first one found near a pin is used).
    static readonly string[] DcGuess = { "p_disdreamcatcherwind01x", "p_disdreamcatcherwind02x", "p_disdreamcatcherwind03x", "p_disdreamcatcherwind04x", "p_disdreamcatcherwind05x" };

    // ---------- dreamcatchers: snap to the real prop ----------
    // The map pin is several metres off the actual dreamcatcher. We find the dreamcatcher prop near the player and use the nearest
    // unmarked dreamcatcher pin to THAT prop (within dcPinRange), so the right pin is marked even when two are close.
    static uint[] dcModels;
    static bool IsDcModel(uint m)
    {
        if (dcModels == null) { dcModels = new uint[DcGuess.Length]; for (int i = 0; i < DcGuess.Length; i++) dcModels[i] = RDR2.Native.MISC.GET_HASH_KEY(DcGuess[i]); }
        return Array.IndexOf(dcModels, m) >= 0;
    }

    Pin DreamcatcherPin(Vector3 pp, float objRange)
    {
        Vector3 best = default(Vector3); float bd = objRange * objRange; bool found = false;
        foreach (var o in World.GetAllObjects())
        {
            if (o == null) continue;
            Vector3 op = o.Position;
            float dx = op.X - pp.X, dy = op.Y - pp.Y, d = dx * dx + dy * dy;
            if (d > bd || Math.Abs(op.Z - pp.Z) > 6f) continue;
            if (!IsDcModel(RDR2.Native.ENTITY.GET_ENTITY_MODEL(o.Handle))) continue;
            bd = d; best = op; found = true;
        }
        if (!found) return null;
        return Nearest(best, dcPinRange, 60f, delegate (Pin q) { return q.Cat == 13 && Eligible(q); });
    }

    // ---------- pins the save itself records: dreamcatchers, bounty posters, hunting requests ----------
    // One list drives Auto Mark (the record flips while playing), Auto Eraser (already set at load) and Auto Unmark (pin done, record not set).
    // Dreamcatchers (game script discoverable_generic): one map discovery per inspected one; index i is the pin "Dreamcatcher DcNumber[i]".
    static readonly int[] DcNumber = { 1, 5, 8, 14, 18, 17, 20, 19, 16, 13, 15, 10, 12, 11, 7, 6, 9, 2, 3, 4 };
    static readonly int[] DcDiscovery = {
        1280505101, 437457038, 787823186, -22914651, -207797345, 152333965, -705591224, -307775564, -1166159519, -164804701,
        -1562042092, -1717629304, -1669917636, -884608551, -1143188730, 1856092306, 1445824426, -2082446577, 2030128465, -597126414 };
    // Bounty posters (bounty_poster script): each is a numbered mission. Its content index is at global 1347702 (49 slots per mission, +15);
    // the content state is at global 12106 (7 slots each, +1), 5 or 6 = completed. A pin counts from the moment the poster is picked up. Benedict Allbright's number is not known: not handled.
    static readonly int[] BountyId = { 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 153, 154, 155 };
    static readonly string[] BountyName = { "Joshua Brown", "Lindsay Wofford", "Mark Johnson", "Ellie Anne Swan", "Robbie Laidlaw", "Anthony Foreman",
        "Otis Skinner", "Elias Green", "Joaquin Arroyo", "Esteban Cortez", "Bart Cavanaugh", "Camille de Millemont", "Herman Zizendorf" };
    // Hunting requests (collectible_posters script): collectable TAXIDERMY_ORDER_0n is found once you take request n; pin "Hunting Request n".

    // Points of Interest (discoverable_generic): one map discovery per examined place. 48 of the 51 pins; names matched by coordinates.
    static readonly string[] PlaceName = {
        "Abandoned Church", "Barrel Rider", "Braithwaites' Secret", "Brush Fire", "Circus Wagons", "Crashed Airship", "Defaced Grave", "Donkey Lady", "Face in Cliff", "Faces in Trees", "Flying Machine", "Fossilized Man", "Frozen Settler", "Giant Remains (Sasquatch Skeleton)", "Grays' Secret", "Hermit Woman", "Jesuit Missionary", "Mammoth Skeleton", "Manmade Mutant", "Meditating Monk", "Meteor House", "Meteorite", "Native Burial Site", "Obelisk", "Oil Derrick", "Old World Scripts", "Pagan Ritual", "Painting in Cabin", "Phonograph", "Register Rock", "Serpent Mound", "Sperm Whale Bones", "Strange Statues Cave", "Strange Statues - Painting", "Tiny Church", "Trading Post", "Warped Tree", "Whale Bones", "Wickiup", "Withered Arm", "Devil's Cave", "Brandywine Drop Station", "Bolger Glade", "Old Tomb", "Trail Trees (I)", "Trail Trees (II)", "Trail Trees (III)", "Trail Trees (IV)" };
    static readonly int[] PlaceHash = {
        -245016475, -617882357, 1067266077, 1292039078, -1721762433, 712585684, 1614617630, 1599532233, -440810089, -1482291365, -1576735250, -65357919, 2004715705, 422665644, -95543768, -1173476934, -159963867, -1155213091, -1245190585, 979428630, -720689005, 317656811, 2097588565, 463289412, 1529964155, 1910189712, 371066, 120200140, -1705330644, 270899202, 894739389, -2113673964, -866955093, -615993722, 731487006, -792295257, 387715582, -1896654834, -804420153, -703551507, 1553391542, 325616917, -452661064, -126421233, 493724241, 1378917331, -1267048347, 1840337620 };

    // Graves (discoverable_generic_location): paying respects at grave i sets bit i of Global_40.f_8863.f_154.
    static readonly string[] GraveName = { "Arthur Morgan", "Jenny Kirk", "Hosea Matthews", "Lenny Summers", "Sean MacGuire", "Davey Callander", "Kieran Duffy", "Susan Grimshaw", "Eagle Flies" };
    bool graveAuto = true;

    // Legendary animals (hunting_zone_* scripts): each species i has a saved record Global_40.f_9319[i]: f_0 = territory found, f_1 = the animal is dead.
    // On death the script also activates the map discovery LegKill[i] (LegArea[i] is the one for the territory).
    static readonly string[] LegName = { "Bharati Grizzly Bear", "Beaver", "Big Horn Ram", "White Bison", "Boar", "Buck", "Tatanka Bison", "Alligator",
        "Cougar", "Coyote", "Elk", "Fox", "Moose", "Panther \"Giaguaro\"", "Pronghorn", "Wolf" };
    static readonly int[] LegKill = { 13083484, 333045931, 1902076494, -453294510, 904770332, 1407413829, 45199580, -140390317,
        1415123831, 1789471985, -2000773121, 21224643, -1026516599, -1026066875, -1536975869, -412469442 };
    static readonly int[] LegArea = { -372503450, 1523666538, 4951849, -1644197791, -1503385932, 87178501, -188752474, -349166975,
        -1290927903, 637563550, 1475355982, 1724443719, 1050506191, 1623565947, -1962265862, 1526203407 };
    bool LegRecordsReadable() { int n = GInt(40 + 9319); return n >= 16 && n <= 40; }
    bool LegDeadFlag(int i) { return LegRecordsReadable() && GInt(40 + 9319 + 1 + i * 4 + 1) == 1; }

    // Treasure hunts (treasure_hunter script): looting stage n marks collectable TREASURE_HUNT_LOOT_nn found. One row per hunt, in order,
    // "stage:pinId". Stages 1 and 5 (where the first map is handed over) have no pin.
    static readonly string[][] Hunts = {
        new[] { "2:DDB630", "3:90DC32", "4:0BE3AC" },
        new[] { "6:3573C5", "7:A8C2E8", "8:690C64" },
        new[] { "9:4939D4", "10:3F1E08", "11:27E7DF", "12:CB3570" },
        new[] { "13:452D7B", "14:839879", "15:92DD65" },
        new[] { "16:992781", "17:7AA398", "18:835197", "19:DA7DB4" },
        new[] { "20:62C03B", "21:D71C14", "22:5E14A2", "23:5FC0B7", "24:A884D6" } };
    bool treasureAuto = true, huntMode; HashSet<string> huntHidden;   // huntHidden = stages Treasure Hunt set to Later itself, to restore when off

    class Record { public Pin Pin; public int Kind, Key, Count; public bool Seen; }   // Kind (12 item request, switch 11); Kind = Auto Unmark row: 5 dreamcatcher, 6 bounty, 7 hunting, 8 place (switch 4), 9 grave (switch 8), 10 treasure stage (switch 9), 11 legendary animal (switch 10)
    static readonly string[] RecordName = { "dreamcatcher", "bounty", "hunting request", "place", "grave", "treasure", "legendary animal", "item request", "item or weapon" };
    readonly List<Record> records = new List<Record>(); bool recordsReady; int recordNext; bool bountyAuto = true, huntingAuto = true;

    // The treasure_hunter script saves a completion flag per hunt when its final loot is taken: Global_40.f_12004.f_7 .. f_12 (the hunts in table order)
    // final stage -> (flag index, bit)
    static readonly int[][] HuntDone = { new[] { 4, 7, 8 }, new[] { 8, 8, 8 }, new[] { 12, 9, 8 }, new[] { 15, 10, 4 }, new[] { 19, 11, 8 }, new[] { 24, 12, 16 } };
    bool HuntFinished(int stage)
    {
        foreach (var h in HuntDone) if (h[0] == stage) return (GInt(40 + 12004 + h[1]) & h[2]) != 0;
        return false;
    }
    unsafe int GInt(int index) { return unchecked((int)*RDR2.Game.GetGlobalPtr(index).MemoryAddress); }

    // collectible items and weapons the save can show: an item still in the satchel, a weapon you own. Only pairs confirmed by real pickups.
    // Sold items are no longer in the satchel, so Auto Unmark for this group is off by default.
    class ItemRec { public string Pin; public int Cat; public uint Hash; public string Model; public ItemRec(string pin, int cat, uint hash, string model) { Pin = pin; Cat = cat; Hash = hash; Model = model; } }
    static readonly ItemRec[] ItemRecs = {
        new ItemRec("Otis Miller and the Boy from New York", 32, 0x4519ED1Bu, null), new ItemRec("Otis Miller and the Arabian Prince", 32, 0x1A70F3CFu, null),
        new ItemRec("Abalone Shell Fragment", 32, 0xE9717275u, null), new ItemRec("Hawk Talon Trinket", 32, 0xDE11F5ADu, null), new ItemRec("Shark Tooth Trinket", 32, 0xB8B51ED1u, null),
        new ItemRec("True Tales of Frank Heck, No.102", 32, 0x114A187Bu, null), new ItemRec("Cat Eye Trinket", 32, 0xC1097FCBu, null), new ItemRec("Black Merino Sheep", 32, 0x581C2677u, null),
        new ItemRec("Otis Miller and the Black-Hearted Lady", 32, 0, "DOCUMENT_BOOK_BLACK_HEART_LADY"), new ItemRec("The Lady of the Manor", 32, 0, "DOCUMENT_BOOK_LADY_MANOR"),
        new ItemRec("Turtle Shell Trinket", 32, 0, "PROVISION_TRINKET_TURTLE_SHELL"), new ItemRec("Old Brass Compass", 32, 0, "PROVISION_OLD_BRASS_COMPASS"),
        new ItemRec("Viking Hatchet", 34, 0x74DC40EDu, null), new ItemRec("Civil War Knife", 34, 0xDA54DD53u, null), new ItemRec("Hunter Hatchet", 34, 0x2A5CF9D6u, null), new ItemRec("Broken Pirate Sword", 34, 0xF79190B4u, null),
        new ItemRec("Double Bit Hatchet", 34, 0xBCC63763u, null), new ItemRec("Rusted Double Bit Hatchet", 34, 0x8F0FDE0Eu, null), new ItemRec("Wide-Blade Knife", 34, 0x0C45B2DEu, null), new ItemRec("Tomahawk", 34, 0xA5E972D7u, null),
        new ItemRec("Hewing Hatchet", 34, 0x1C02870Cu, null), new ItemRec("Rusted Hunter Hatchet", 34, 0xE470B7ADu, null), new ItemRec("Antler Knife", 34, 0x2BC12CDAu, null), new ItemRec("Ancient Tomahawk", 34, 0x7F23B6C7u, null),
        new ItemRec("Rare Shotgun", 34, 0x2250E150u, null), new ItemRec("Otis Miller's Revolver", 34, 0xE195D259u, null) };

    bool ItemFound(int key)
    {
        var ir = ItemRecs[key];
        uint h = ir.Hash != 0 ? ir.Hash : RDR2.Native.MISC.GET_HASH_KEY(ir.Model);
        if (ir.Cat == 34) return RDR2.Native.WEAPON.HAS_PED_GOT_WEAPON(Game.Player.Character.Handle, h, 0, false);
        int inv = RDR2.Native.Function.Call<bool>(0x7C7E4AB748EA3B07UL, new RDR2.Native.InputArgument[0]) ? 5 : 1;
        return RDR2.Native.Function.Call<int>(0xE787F05DFC977BDEUL, new RDR2.Native.InputArgument[] { inv, unchecked((int)h), false }) > 0;
    }

    bool Found(Record r)
    {
        if (r.Kind == 13) return ItemFound(r.Key);
        if (r.Kind == 12) return HandedOver(r.Key) || ItemCount(r.Key) > 0;
        if (r.Kind == 5) return RDR2.Native.MAP._MAP_IS_DISCOVERY_ACTIVE(unchecked((uint)DcDiscovery[r.Key]));
        if (r.Kind == 8) return RDR2.Native.MAP._MAP_IS_DISCOVERY_ACTIVE(unchecked((uint)PlaceHash[r.Key]));
        if (r.Kind == 11) return RDR2.Native.MAP._MAP_IS_DISCOVERY_ACTIVE(unchecked((uint)LegKill[r.Key])) || LegDeadFlag(r.Key);
        if (r.Kind == 9) return (GInt(40 + 8863 + 154) & (1 << r.Key)) != 0;
        if (r.Kind == 10) return RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(RDR2.Native.MISC.GET_HASH_KEY("TREASURE_HUNT_LOOT_" + r.Key.ToString("00"))) > 0 || HuntFinished(r.Key);
        if (r.Kind == 7) return RDR2.Native.COLLECTION._COLLECTABLE_GET_NUM_FOUND(RDR2.Native.MISC.GET_HASH_KEY("TAXIDERMY_ORDER_0" + r.Key)) > 0;
        // bounty: poster picked up (the mission is on the accepted list, Global_40.f_450, count at f_1094) or already completed
        int count = GInt(40 + 1094);
        for (int i = 0; i < count && i < 200; i++) if (GInt(40 + 450 + 1 + i) == r.Key) return true;
        int content = GInt(1347702 + 1 + r.Key * 49 + 15);
        if (content <= 0 || content >= 771) return false;
        int state = GInt(12106 + 1 + content * 7 + 1);
        return state == 5 || state == 6;
    }

    void AddRecord(int kind, int key, int cat, string nameEnd)
    {
        Pin pin = pins.Find(delegate (Pin q) { return q.Cat == cat && q.Name == nameEnd; }) ?? pins.Find(delegate (Pin q) { return q.Cat == cat && q.Name.EndsWith(nameEnd); });
        if (pin != null) records.Add(new Record { Pin = pin, Kind = kind, Key = key });
        else Log("Records: no pin named '" + nameEnd + "'");
    }

    void BuildRecords()
    {
        records.Clear();
        for (int i = 0; i < 20; i++) AddRecord(5, i, 13, "Dreamcatcher " + DcNumber[i]);
        for (int n = 1; n <= 5; n++) AddRecord(7, n, 16, "Hunting Request " + n);
        foreach (var hunt in Hunts) foreach (var stage in hunt)
        {
            var a = stage.Split(':'); Pin pin = PinById(a[1]);
            if (pin != null) records.Add(new Record { Pin = pin, Kind = 10, Key = int.Parse(a[0]) });
        }
        for (int i = 0; i < GraveName.Length; i++) AddRecord(9, i, 15, GraveName[i]);
        for (int i = 0; i < PlaceName.Length; i++) AddRecord(8, i, 20, PlaceName[i]);
        for (int i = 0; i < LegName.Length; i++) AddRecord(11, i, 18, "Legendary " + LegName[i]);
        // camp item requests: only trust the table if it has the size this game version should have
        if (GInt(40 + 6563) == 10) for (int i = 0; i < ItemReq.Length; i++) AddRecord(12, ItemReq[i], 17, ItemName[i]);
        else Log("Records: camp request table not as expected (" + GInt(40 + 6563) + "), item requests left alone");
        for (int i = 0; i < ItemRecs.Length; i++) AddRecord(13, i, ItemRecs[i].Cat, ItemRecs[i].Pin);
        Log("Legendary records: array size " + GInt(40 + 9319));
        for (int i = 0; i < LegName.Length; i++)
            Log("Legendary " + LegName[i] + ": killDiscovery=" + RDR2.Native.MAP._MAP_IS_DISCOVERY_ACTIVE(unchecked((uint)LegKill[i]))
                + " areaDiscovery=" + RDR2.Native.MAP._MAP_IS_DISCOVERY_ACTIVE(unchecked((uint)LegArea[i]))
                + (LegRecordsReadable() ? " territoryFlag=" + GInt(40 + 9319 + 1 + i * 4) + " deadFlag=" + GInt(40 + 9319 + 1 + i * 4 + 1) : ""));
        // the bounty numbers are read from game memory: only trust them if both tables have the size this game version should have
        int missions = GInt(1347702), contents = GInt(12106);
        if (missions == 200 && contents == 771) for (int i = 0; i < BountyId.Length; i++) AddRecord(6, BountyId[i], 10, "- " + BountyName[i]);
        else Log("Records: bounty tables not as expected (" + missions + ", " + contents + "), bounty posters left alone");
    }

    // at load: mark the ones this save already records
    void CatchUpRecords()
    {
        BuildRecords();
        var found = new int[9]; var marked = new int[9];
        foreach (var r in records)
        {
            r.Seen = Found(r);
            if (r.Kind == 12)
            {
                r.Count = ItemCount(r.Key);
                if (Lootable(r.Key)) r.Seen = HandedOver(r.Key);
                Log("Item request: " + r.Pin.Name + ": in satchel " + r.Count + ", handed over " + HandedOver(r.Key));
                if (!Found(r)) continue;
            }
            else if (!r.Seen) continue;
            found[r.Kind - 5]++;
            if (r.Kind == 8) Log("Places: " + r.Pin.Name + " is recorded as examined in this save");
            if (catchUp && Eligible(r.Pin)) { MarkDoneQuiet(r.Pin, "eraser-" + RecordName[r.Kind - 5]); marked[r.Kind - 5]++; }
        }
        { var sb = new System.Text.StringBuilder("Treasure hunt flags f_1..f_12:"); for (int k = 1; k <= 12; k++) sb.Append(" ").Append(k).Append("=").Append(GInt(40 + 12004 + k).ToString("x")); Log(sb.ToString()); }
        recordsReady = true;
        ApplyHunt();
        for (int k = 0; k < 9; k++) Log("Eraser " + RecordName[k] + "s: " + found[k] + " recorded in this save, " + marked[k] + " newly marked");
    }

    // while playing: mark one the moment the game records it
    void PollRecords(int now)
    {
        if (!recordsReady || now < recordNext) return;
        recordNext = now + 500;
        try
        {
            bool stageChanged = false; Record looted = null;
            foreach (var r in records)
            {
                bool f;
                if (r.Kind == 12 && Lootable(r.Key))
                {
                    PollLootable(r);
                    f = HandedOver(r.Key);   // only the handover goes through the common path below
                }
                else f = Found(r);
                if (r.Kind == 10 && f != r.Seen) { stageChanged = true; if (f) looted = r; }
                bool auto = r.Kind == 5 ? dcAuto : r.Kind == 6 ? bountyAuto : r.Kind == 7 ? huntingAuto : r.Kind == 9 ? graveAuto : r.Kind == 10 ? treasureAuto : r.Kind == 11 ? legendaryOn : r.Kind == 12 ? itemAuto : r.Kind == 13 ? false : journalAuto;
                if (master && f && !r.Seen && auto && Eligible(r.Pin)) MarkDone(r.Pin, RecordName[r.Kind - 5] + "-recorded");
                r.Seen = f;
            }
            if (stageChanged) ApplyHunt();
            if (looted != null) RemindNextStage(looted);
        }
        catch (Exception ex) { recordNext = now + 30000; Log("Record poll error: " + ex.Message); }
    }

    // ---------- exotics: orchids grow back, so a picked one is set to Later until the game lets it grow again ----------
    // The save keeps every picked plant ("SavedHerbs", Global_27573[500 /*9*/]): f_0 = plant type, f_1 = packed position, f_2 = game date it was
    // picked, f_4[4] = the plants of the patch (bit 30 = exists, bit 12 = picked). The herb_* scripts give a picked plant back 3 game months after
    // f_2; the oldest entry is also overwritten once 500 newer spots exist. The pins follow that record: no timer and no computer clock.
    static readonly int[] OrchidTypes = { 1, 9, 10, 14, 17, 21, 22, 24, 25, 30, 32, 35, 36 };
    const int HerbBase = 27573, DateNow = 1899515;
    bool exoticOn = true;
    readonly HashSet<string> exoticHidden = new HashSet<string>();   // pins this feature set to Later (your own Later marks are never removed)
    readonly HashSet<string> exoticLogged = new HashSet<string>();
    int exoticNext; bool exoticBad;
    string ExoticFile() { return Path.Combine(dir, "exotic_timers.txt"); }
    void LoadExotic()
    {
        try { if (File.Exists(ExoticFile())) foreach (var l in File.ReadAllLines(ExoticFile())) { var id = l.Split(';')[0].Trim(); if (id.Length > 0) exoticHidden.Add(id); } }
        catch (Exception ex) { Log("Exotic load error: " + ex.Message); }
    }
    void SaveExotic()
    {
        try { File.WriteAllLines(ExoticFile(), new List<string>(exoticHidden).ToArray()); }
        catch (Exception ex) { Log("Exotic save error: " + ex.Message); }
    }
    void RestoreExotic()
    {
        foreach (var id in exoticHidden) { Pin pin = PinById(id); if (pin != null) SetLater(pin, false); }
        exoticHidden.Clear(); SaveExotic();
    }
    // game dates are packed year<<26 | month<<22 | day<<17 | hour<<12 | minute<<6 | second, so they compare as plain numbers
    static uint RegrowDate(uint picked)
    {
        uint month = ((picked >> 22) & 15) + 3, year = picked >> 26;
        if (month > 11) { month -= 12; year++; }
        return (picked & 0x3FFFFFu) | (month << 22) | (year << 26);
    }

    HashSet<string> PickedOrchidPins()
    {
        var want = new HashSet<string>();
        uint today = unchecked((uint)GInt(DateNow));
        for (int i = 0; i < 500; i++)
        {
            int e = HerbBase + 1 + i * 9;
            if (Array.IndexOf(OrchidTypes, GInt(e)) < 0) continue;
            int present = 0, left = 0;
            for (int k = 0; k < 4; k++) { int f = GInt(e + 4 + 1 + k); if ((f & 0x40000000) != 0) { present++; if ((f & 4096) == 0) left++; } }
            if (present == 0 || left > 0) continue;
            uint picked = unchecked((uint)GInt(e + 2));
            if (today > RegrowDate(picked)) continue;
            int packed = GInt(e + 1);
            float x = (packed & 32767) * ((packed & 0x40000000) != 0 ? 1f : -1f);
            float y = ((packed >> 15) & 32767) * ((packed & unchecked((int)0x80000000)) != 0 ? 1f : -1f);
            Pin at = null; float best = 30f * 30f;
            foreach (var q in pins)
            {
                if (q.Cat != 14 || q.Name.StartsWith("Rare Birds")) continue;
                float dx = q.X - x, dy = q.Y - y, d = dx * dx + dy * dy;
                if (d < best) { best = d; at = q; }
            }
            if (exoticLogged.Add(x + "," + y))
                Log("Exotic: picked plant at " + x + ", " + y + " -> " + (at == null ? "no orchid pin within 30 m" : at.Name + " (" + at.Id + "), " + Math.Sqrt(best).ToString("0") + " m"));
            if (at == null) continue;
            foreach (var q in pins)
            {
                if (q.Cat != 14 || q.Name.StartsWith("Rare Birds")) continue;
                float dx = q.X - at.X, dy = q.Y - at.Y; if (dx * dx + dy * dy <= 9f) want.Add(q.Id);
            }
        }
        return want;
    }

    void PollExotic(int now)
    {
        if (now < exoticNext) return;
        exoticNext = now + 1000;
        if (!exoticOn || !master || !catOn[14]) return;
        try
        {
            if (GInt(HerbBase) != 500)
            {
                if (!exoticBad) { exoticBad = true; Log("Exotic: picked-plant list not as expected (" + GInt(HerbBase) + "), orchids left alone"); }
                return;
            }
            var want = PickedOrchidPins();
            bool changed = false;
            foreach (var id in new List<string>(exoticHidden))
            {
                if (want.Contains(id)) continue;
                exoticHidden.Remove(id); changed = true;
                Pin pin = PinById(id); if (pin != null) { SetLater(pin, false); Log("Exotic: " + pin.Name + " (" + id + ") can grow again, Later removed"); }
            }
            foreach (var id in want)
            {
                Pin pin = PinById(id);
                if (pin == null || IsDone(pin) || IsLater(pin)) continue;
                SetLater(pin, true); exoticHidden.Add(id); changed = true;
            }
            if (changed) SaveExotic();
        }
        catch (Exception ex) { exoticNext = now + 30000; Log("Exotic poll error: " + ex.Message); }
    }

    // ---------- Treasure Hunt: show only the next stage of each hunt ----------
    bool IsHuntPin(Pin p) { return records.Exists(delegate (Record r) { return r.Kind == 10 && r.Pin == p; }); }
    string HuntFile() { return Path.Combine(dir, "treasure_hidden.txt"); }
    void LoadHidden()
    {
        if (huntHidden != null) return;
        huntHidden = new HashSet<string>();
        try { if (File.Exists(HuntFile())) foreach (var l in File.ReadAllLines(HuntFile())) if (l.Trim().Length == 6) huntHidden.Add(l.Trim()); } catch { }
    }
    void SaveHidden() { try { File.WriteAllLines(HuntFile(), new List<string>(huntHidden).ToArray()); } catch (Exception e) { Log("Treasure file error: " + e.Message); } }

    // ---------- the mod's own "Later" flag (its L key): memory for the live map, settings.json so it survives a restart ----------
    static readonly Regex LaterRx = new Regex("\"later\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);

    bool IsLater(Pin pin)
    {
        long i;
        if (memOk && memIndex.TryGetValue(pin.Id, out i))
            return Marshal.ReadByte(new IntPtr(Marshal.ReadInt64(modBase, (int)OffPinsData) + i * PinStride + OffLater)) != 0;
        try
        {
            var mt = LaterRx.Match(File.ReadAllText(settingsPath));
            return mt.Success && mt.Groups[1].Value.IndexOf(pin.Id, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch { return false; }
    }

    void SetLater(Pin pin, bool later)
    {
        long i;
        if (memOk && memIndex.TryGetValue(pin.Id, out i))
        {
            long data = Marshal.ReadInt64(modBase, (int)OffPinsData);
            Marshal.WriteByte(new IntPtr(data + i * PinStride + OffLater), (byte)(later ? 1 : 0));
            Marshal.WriteInt64(modBase, (int)OffCache, 0); Marshal.WriteInt64(modBase, (int)OffCache + 8, 0); Marshal.WriteInt64(modBase, (int)OffCache2, 0);
        }
        try
        {
            var txt = File.ReadAllText(settingsPath);
            var mt = LaterRx.Match(txt); if (!mt.Success) return;
            var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in IdRx.Matches(mt.Groups[1].Value)) ids.Add(m.Groups[1].Value.ToUpperInvariant());
            if (!(later ? ids.Add(pin.Id.ToUpperInvariant()) : ids.Remove(pin.Id.ToUpperInvariant()))) return;   // already as wanted
            var sb = new StringBuilder("\"later\": [\n");
            int n = 0;
            foreach (var x in ids) { sb.Append("            \"").Append(x).Append('"'); if (++n < ids.Count) sb.Append(','); sb.Append('\n'); }
            sb.Append("        ]");
            var tmp = settingsPath + ".amd.tmp";
            File.WriteAllText(tmp, txt.Substring(0, mt.Index) + sb + txt.Substring(mt.Index + mt.Length), new UTF8Encoding(false));
            File.Copy(tmp, settingsPath, true); File.Delete(tmp);
            lastMtime = DateTime.MinValue;   // make the next refresh re-read the file
        }
        catch (Exception e) { Log("File write error: " + e.Message); }
    }

    // earlier stages = done, the next one = visible, the ones after it = Later
    void ApplyHunt()
    {
        if (!huntMode || !recordsReady || !catOn[24]) return;
        LoadHidden();
        int waiting = 0;
        foreach (var hunt in Hunts)
        {
            var stages = records.FindAll(delegate (Record r) { return r.Kind == 10 && Array.Exists(hunt, delegate (string h) { return h.EndsWith(":" + r.Pin.Id); }); });
            int next = 0;
            for (int i = 0; i < stages.Count; i++) if (Found(stages[i])) next = i + 1;   // the stage after the furthest one looted
            for (int i = 0; i < stages.Count; i++)
            {
                Pin pin = stages[i].Pin;
                if (i < next)
                {
                    if (!IsDone(pin)) MarkDoneQuiet(pin, "hunt-earlier-stage");
                    SetLater(pin, false); huntHidden.Remove(pin.Id);
                }
                else
                {
                    if (IsDone(pin)) UnmarkPin(pin, i == next ? "hunt-next-stage" : "hunt-not-reached");
                    if (i == next)
                    {
                        if (huntHidden.Remove(pin.Id)) { SetLater(pin, false); Log("Treasure Hunt: " + pin.Name + " is the next stage, Later removed"); }
                    }
                    else
                    {
                        waiting++;
                        if (!IsLater(pin)) { SetLater(pin, true); huntHidden.Add(pin.Id); Log("Treasure Hunt: " + pin.Name + " set to Later"); }
                    }
                }
            }
        }
        SaveHidden();
        Log("Treasure Hunt applied: " + waiting + " later stages waiting");
    }

    // Treasure Hunt: once the "Completed" message is gone, say that the following stage is on the map now
    string nextToast;
    void RemindNextStage(Record looted)
    {
        if (!huntMode || !notify || !catOn[24]) return;
        foreach (var hunt in Hunts)
        {
            if (!Array.Exists(hunt, delegate (string h) { return h.EndsWith(":" + looted.Pin.Id); })) continue;
            var stages = records.FindAll(delegate (Record r) { return r.Kind == 10 && Array.Exists(hunt, delegate (string h) { return h.EndsWith(":" + r.Pin.Id); }); });
            int next = 0;
            for (int i = 0; i < stages.Count; i++) if (Found(stages[i])) next = i + 1;
            if (next >= stages.Count) return;   // that was the last one
            nextToast = "Next stage is now on the map: " + stages[next].Pin.Name;
            Log("Treasure Hunt reminder: " + stages[next].Pin.Name);
        }
    }

    // switched off: give back the later stages this option set aside
    void RestoreHunt()
    {
        if (!recordsReady) return;
        LoadHidden();
        foreach (var r in records) if (r.Kind == 10 && huntHidden.Contains(r.Pin.Id)) SetLater(r.Pin, false);
        huntHidden.Clear(); SaveHidden();
        Log("Treasure Hunt off: later stages restored");
    }

    void ReverseRecords(ref bool anyBad, ref bool anyReport)
    {
        for (int kind = 5; kind <= 13; kind++)
        {
            if (kind == 10 && huntMode) continue;   // Treasure Hunt manages these pins itself
            var bad = new List<Pin>();
            foreach (var r in records) if (r.Kind == kind && IsDone(r.Pin) && !Found(r)) bad.Add(r.Pin);
            if (bad.Count == 0) continue;
            if (kind == 13 && !(reverseUnmark && unmarkCat[12])) { foreach (var q in bad) Log("Clean Up: " + q.Name + " (" + q.Id + ") is marked done but its item is not in the satchel / not owned (it may have been sold)"); continue; }
            anyBad = true;
            string label = RecordName[kind - 5], many = bad.Count + " " + label;
            foreach (var q in bad) Log("Clean Up: " + q.Name + " (" + q.Id + ") is marked done but NOT recorded in this save");
            if (reverseUnmark && unmarkCat[kind == 8 ? 4 : kind == 9 ? 8 : kind == 10 ? 9 : kind == 11 ? 10 : kind == 12 ? 11 : kind == 13 ? 12 : kind])   // places share the "Points of Interest" switch
            {
                foreach (var q in bad) UnmarkPin(q, "auto-unmark-" + label);
                reverseNotes.Add("Unmarked " + many + (bad.Count == 1 ? "" : "s") + " not found in this save");
            }
            else { anyReport = true; reverseNotes.Add(many + " pin" + (bad.Count == 1 ? "" : "s") + " completed on the map but not in this save"); }
        }
    }

    // ---------- camp item requests ----------
    // The save keeps one "handed over" bit per camp request: Global_40.f_6563.f_271, bit = request id (set together with the
    // CAMP_REQUESTS_COMPLETED stat). Until then, holding the item also counts. Lenny's watch and Tilly's necklace are ordinary
    // silver valuables you can loot elsewhere (any of them satisfies the request): one in your satchel counts at load, but
    // while playing only one that arrives while you stand at the pin does.
    static readonly int[] ItemReq = { 5, 6, 8, 12, 13, 14, 16, 17, 20 };
    static readonly string[] ItemName = { "Dutch's Pipe", "Shrew in the Fog", "Penny Dreadful Comic Book", "Silver Pocket Watch", "Fountain Pen",
        "Pocket Mirror", "Naval Compass", "Harmonica", "Gold Pendant Necklace" };
    static readonly string[] ItemModel = { "PROVISION_COMP_DUTCH_PIPE", "DOCUMENT_BOOK_SHREW", "DOCUMENT_BOOK_BLACK_HEART_LADY", "PROVISION_POCKET_WATCH_SILVER", "PROVISION_MARYS_FOUNTAIN_PEN",
        "PROVISION_MOLLYS_POCKET_MIRROR", "PROVISION_PEARSONS_NAVAL_COMPASS", "PROVISION_SADIES_HARMONICA", "PROVISION_NECKLACE_SILVER" };
    bool itemAuto = true;

    static bool Lootable(int request) { return request == 12 || request == 20; }
    bool HandedOver(int request) { return (GInt(40 + 6563 + 271) & (1 << request)) != 0; }

    int ItemCount(int request)
    {
        int inv = RDR2.Native.Function.Call<bool>(0x7C7E4AB748EA3B07UL, new RDR2.Native.InputArgument[0]) ? 5 : 1;   // same choice the game scripts make
        return RDR2.Native.Function.Call<int>(0xE787F05DFC977BDEUL, new RDR2.Native.InputArgument[] { inv, unchecked((int)RDR2.Native.MISC.GET_HASH_KEY(ItemModel[Array.IndexOf(ItemReq, request)])), false });
    }

    // while playing: did a watch / necklace just arrive in the satchel while you were at its pin?
    const float LootRange = 10f;
    void PollLootable(Record r)
    {
        int n = ItemCount(r.Key);
        bool arrived = n > r.Count && Dist2D(r.Pin, Game.Player.Character.Position) <= LootRange;
        if (n != r.Count) Log("Item request: " + r.Pin.Name + " count " + r.Count + " -> " + n + ", " + Dist2D(r.Pin, Game.Player.Character.Position).ToString("0") + " m from its pin");
        r.Count = n;
        if (arrived && master && itemAuto && Eligible(r.Pin)) MarkDone(r.Pin, "item-picked-up");
    }

    // ---------- Spoiler Proof: follow the story chapter ----------
    // Global_40.f_4283 is the current camp (0 Colter ... 8 Beecher's Hope), which gives the chapter. Chapter 0..7 = the mission
    // categories: Chapter 1-6, Epilogue 1-2. Pins of later chapters are set to Later, pins of earlier ones are marked done.
    // Item requests are only hidden, never completed by chapter: their own record says whether you did them.
    // Only marks this option made itself are ever taken back (spoiler_marks.txt).
    static readonly int[] CampChapter = { 0, 1, 2, 3, 4, 4, 5, 6, 7 };
    bool spoilerMode = true;   // on until switched off in the panel
    int spoilerNext, spoilerSeen = -1, spoilerApplied = -1, spoilerSince;
    string spoilerProgress = "", progressSeen = ""; int progressSince;
    HashSet<string> spoilerLater, spoilerDone;
    string SpoilerFile() { return Path.Combine(dir, "spoiler_marks.txt"); }

    int ChapterNow() { int camp = GInt(40 + 4283); return camp >= 0 && camp < CampChapter.Length ? CampChapter[camp] : -1; }

    static int PinChapter(Pin p)
    {
        if (p.Cat >= 0 && p.Cat <= 7) return p.Cat;
        if (p.Cat != 8 && p.Cat != 9 && p.Cat != 17) return -1;
        if (p.Name.Length > 4 && p.Name[3] == '.' && p.Name.StartsWith("Ch") && p.Name[2] >= '1' && p.Name[2] <= '6') return p.Name[2] - '1';
        return p.Cat == 17 ? 1 : -1;   // Dutch's Pipe and Tilly's necklace carry no prefix: camp requests start in Chapter 2
    }

    // ---------- Spoiler Proof inside the current chapter: finished missions done, the next one shown, the rest Later ----------
    // Spoiler Proof inside the current chapter: the game decides which missions are available (it puts a blip on the map for each one).
    // Finished = done, available or running = visible, everything else = Later.
    static readonly Regex NumeralRx = new Regex(@"^(.*?)[\s(]+(VII|VI|V|IV|III|II|I)\)?$");

    static string Plain(string title)
    {
        var sb = new StringBuilder();
        foreach (char ch in title) if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
    static string Bare(string pinName) { return pinName.Length > 5 && pinName[3] == '.' && (pinName.StartsWith("Ch") || pinName.StartsWith("Ep")) ? pinName.Substring(4).Trim() : pinName; }

    // pin id -> the content numbers of the game missions with the same title
    Dictionary<string, List<int[]>> missionOf;   // pin id -> { content number, global index of the mission blip }
    unsafe string GString(int index) { return Marshal.PtrToStringAnsi(new IntPtr((void*)RDR2.Game.GetGlobalPtr(index).MemoryAddress), 8).Split('\0')[0]; }

    void BuildMissions()
    {
        if (missionOf != null) return;
        int story = GInt(1835011), other = GInt(1347702);
        if (story < 78 || story > 100 || other != 200 || GInt(12106) != 771) { Log("Spoiler Proof: mission tables not as expected (" + story + ", " + other + "), current chapter left alone"); missionOf = new Dictionary<string, List<int[]>>(); return; }
        var byTitle = new Dictionary<string, List<int[]>>();
        for (int t = 0; t < 2; t++)
        {
            int size = t == 0 ? 74 : 49, start = (t == 0 ? 1835011 : 1347702) + 1;
            for (int i = 0; i < (t == 0 ? story : other); i++)
            {
                int content = GInt(start + i * size + (t == 0 ? 1 : 15));
                string code = GString(start + i * size + (t == 0 ? 8 : 3));
                if (content <= 0 || content >= 771 || code.Length == 0) continue;
                string title = RDR2.Native.HUD.GET_STRING_FROM_HASH_KEY(RDR2.Native.MISC.GET_HASH_KEY(code));
                if (logMissions) Log("Mission " + t + ":" + i + " " + code + " state " + GInt(12106 + 1 + content * 7 + 1) + " '" + title + "'");
                if (string.IsNullOrEmpty(title)) continue;
                string key = Plain(title);
                if (!byTitle.ContainsKey(key)) byTitle[key] = new List<int[]>();
                byTitle[key].Add(new int[] { content, start + i * size + (t == 0 ? 27 : 37) });
            }
        }
        missionOf = new Dictionary<string, List<int[]>>();
        foreach (var pin in pins)
        {
            if (pin.Cat > 8) continue;
            string name = Bare(pin.Name);
            var num = NumeralRx.Match(name);
            List<int[]> found;
            if (byTitle.TryGetValue(Plain(name), out found) || (num.Success && byTitle.TryGetValue(Plain(num.Groups[1].Value), out found) && found.Count == 1)) missionOf[pin.Id] = found;
            else Log("Spoiler Proof: no game mission titled '" + name + "'");
        }
    }

    // finished = the game says so, or the pin is marked done by something other than this option's chapter marks
    bool Finished(Pin p)
    {
        List<int[]> list;
        if (missionOf != null && missionOf.TryGetValue(p.Id, out list))
            foreach (var c in list) { int state = GInt(12106 + 1 + c[0] * 7 + 1); if (state == 5 || state == 6) return true; }
        return IsDone(p) && !(spoilerDone != null && spoilerDone.Contains(p.Id));
    }

    // available now: the game has a blip for it, or it is the mission being played
    // once a mission has been seen available it stays visible until finished: blips vanish for a while after other missions
    // start or end, and that must never hide it again or (when none is left) reveal the whole chapter
    HashSet<string> openSeen = new HashSet<string>(); int openSeenChapter = -1;
    bool Available(Pin p)
    {
        List<int[]> list;
        if (missionOf == null || !missionOf.TryGetValue(p.Id, out list)) return true;
        if (openSeen.Contains(p.Id)) return true;
        foreach (var c in list)
        {
            int state = GInt(12106 + 1 + c[0] * 7 + 1);
            if (state >= 1 && state <= 4) { openSeen.Add(p.Id); return true; }
            int blip = GInt(c[1]);
            if (blip != 0 && RDR2.Native.MAP.DOES_BLIP_EXIST(blip)) { openSeen.Add(p.Id); return true; }
        }
        return false;
    }

    // a mission is being played: its state is 1-3 and the other blips may be gone for a while
    bool MissionRunning()
    {
        if (missionOf == null) return false;
        foreach (var list in missionOf.Values) foreach (var c in list) { int state = GInt(12106 + 1 + c[0] * 7 + 1); if (state >= 1 && state <= 3) return true; }
        return false;
    }

    // camp job (start of its name) -> the mission that opens it. Jobs not listed are open from the start of the chapter.
    static readonly string[][] JobGate = {
        new[] { "Hunting with Charles", "Exit Pursued by a Bruised Ego" }, new[] { "Home Robbery with Javier", "The First Shall Be Last" },
        new[] { "Debt Owed by", "Money Lending and Other Sins I" },
        new[] { "Home Robbery with Sean", "The New South" }, new[] { "Fishing with", "The New South" },
        new[] { "Debt Owed by Gwyn", "Money Lending and Other Sins IV" }, new[] { "Debt Owed by Winton", "Money Lending and Other Sins IV" },
        new[] { "Hunting with Pearson", "Help a Brother Out" }, new[] { "Rustling with Uncle", "Help a Brother Out" },
        new[] { "Debt Owed by Algie", "Money Lending and Other Sins V" } };

    // the unfinished pins of this chapter whose mission is not available yet
    HashSet<Pin> NotYet(int chapter)
    {
        var wait = new HashSet<Pin>(); int open = 0, mapped = 0;
        foreach (var p in pins)
        {
            if (p.Cat > 8 || PinChapter(p) != chapter || !missionOf.ContainsKey(p.Id) || Finished(p)) continue;
            mapped++;
            if (Available(p)) open++; else wait.Add(p);
        }
        if (mapped > 0 && open == 0) { Log("Spoiler Proof: no mission of this chapter has a blip, nothing hidden"); wait.Clear(); }
        else Log("Spoiler Proof: " + open + " missions available, " + wait.Count + " not yet");
        // camp jobs open up after a mission (from the story flowcharts); a pin of that name which is not a game mission never blocks
        foreach (var p in pins)
        {
            if (p.Cat != 9 || PinChapter(p) != chapter) continue;
            string need = null;
            foreach (var g in JobGate) if (Bare(p.Name).StartsWith(g[0])) need = g[1];
            if (need == null) continue;
            var gate = pins.Find(delegate (Pin q) { return q.Cat <= 8 && PinChapter(q) <= chapter && Bare(q.Name) == need && missionOf.ContainsKey(q.Id); });
            if (gate != null && !Finished(gate)) wait.Add(p);
        }
        return wait;
    }

    // changes when a mission of the current chapter is finished
    string Progress(int chapter)
    {
        var sb = new StringBuilder();
        foreach (var p in pins) if (p.Cat <= 8 && PinChapter(p) == chapter && missionOf != null && missionOf.ContainsKey(p.Id)) sb.Append(Finished(p) ? 2 : Available(p) ? 1 : 0);
        return sb.ToString();
    }

    void LoadSpoiler()
    {
        if (spoilerLater != null) return;
        spoilerLater = new HashSet<string>(); spoilerDone = new HashSet<string>();
        try
        {
            if (File.Exists(SpoilerFile())) foreach (var l in File.ReadAllLines(SpoilerFile()))
            {
                var a = l.Split(';'); if (a.Length < 2) continue;
                (a[0] == "L" ? spoilerLater : spoilerDone).Add(a[1].Trim());
            }
        }
        catch (Exception e) { Log("Spoiler load error: " + e.Message); }
    }
    void SaveSpoiler()
    {
        var lines = new List<string>();
        foreach (var id in spoilerLater) lines.Add("L;" + id);
        foreach (var id in spoilerDone) lines.Add("D;" + id);
        try { File.WriteAllLines(SpoilerFile(), lines.ToArray()); }
        catch (Exception e) { Log("Spoiler save error: " + e.Message); }
    }

    // many pins at once: flags go to the live map one by one, settings.json is rewritten only once
    void SetFlags(List<Pin> list, int offset, bool on)
    {
        if (!memOk || list.Count == 0) return;
        long data = Marshal.ReadInt64(modBase, (int)OffPinsData);
        foreach (var pin in list)
        {
            long i; if (!memIndex.TryGetValue(pin.Id, out i)) continue;
            Marshal.WriteByte(new IntPtr(data + i * PinStride + offset), (byte)(on ? 1 : 0));
            if (offset == OffDone && on) Marshal.WriteByte(new IntPtr(data + i * PinStride + OffLater), 0);
        }
        Marshal.WriteInt64(modBase, (int)OffCache, 0); Marshal.WriteInt64(modBase, (int)OffCache + 8, 0); Marshal.WriteInt64(modBase, (int)OffCache2, 0);
    }

    void EditList(string key, Regex rx, List<Pin> list, bool add)
    {
        if (list.Count == 0) return;
        try
        {
            var txt = File.ReadAllText(settingsPath);
            var mt = rx.Match(txt); if (!mt.Success) return;
            var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in IdRx.Matches(mt.Groups[1].Value)) ids.Add(m.Groups[1].Value.ToUpperInvariant());
            foreach (var pin in list) { if (add) ids.Add(pin.Id.ToUpperInvariant()); else ids.Remove(pin.Id.ToUpperInvariant()); }
            var sb = new StringBuilder("\"" + key + "\": [\n");
            int n = 0;
            foreach (var x in ids) { sb.Append("            \"").Append(x).Append('"'); if (++n < ids.Count) sb.Append(','); sb.Append('\n'); }
            sb.Append("        ]");
            var tmp = settingsPath + ".amd.tmp";
            File.WriteAllText(tmp, txt.Substring(0, mt.Index) + sb + txt.Substring(mt.Index + mt.Length), new UTF8Encoding(false));
            File.Copy(tmp, settingsPath, true); File.Delete(tmp);
            lastMtime = DateTime.MinValue;
        }
        catch (Exception e) { Log("File write error: " + e.Message); }
    }

    void ChangeMarks(List<Pin> later, List<Pin> unlater, List<Pin> complete, List<Pin> uncomplete)
    {
        SetFlags(later, OffLater, true); EditList("later", LaterRx, later, true);
        SetFlags(unlater, OffLater, false); EditList("later", LaterRx, unlater, false);
        SetFlags(complete, OffDone, true); EditList("done", DoneRx, complete, true); EditList("later", LaterRx, complete, false);
        SetFlags(uncomplete, OffDone, false); EditList("done", DoneRx, uncomplete, false);
        foreach (var p in complete) { done.Add(p.Id); mine.Add(p.Id); }
        foreach (var p in uncomplete) { done.Remove(p.Id); mine.Remove(p.Id); }
        if (complete.Count + uncomplete.Count > 0) { try { File.WriteAllLines(minePath, new List<string>(mine).ToArray()); } catch { } }
    }

    // a mark you removed yourself stays removed: a pin already on our list is not marked a second time
    void ApplySpoiler(bool announce)
    {
        if (!spoilerMode || !recordsReady) return;
        int chapter = ChapterNow();
        if (chapter < 0) { Log("Spoiler Proof: camp value " + GInt(40 + 4283) + " not understood, nothing changed"); return; }
        if (openSeenChapter != chapter) { openSeen.Clear(); openSeenChapter = chapter; }
        spoilerApplied = chapter;
        LoadSpoiler();
        var later = new List<Pin>(); var unlater = new List<Pin>(); var complete = new List<Pin>(); var uncomplete = new List<Pin>();
        int hidden = 0, finished = 0;
        BuildMissions();
        var notYet = NotYet(chapter);
        foreach (var pin in pins)
        {
            int c = PinChapter(pin);
            if (c < 0 || !catOn[pin.Cat]) continue;
            if (c > chapter)
            {
                if (spoilerDone.Remove(pin.Id) && IsDone(pin)) uncomplete.Add(pin);
                else if (IsDone(pin)) continue;
                hidden++;
                if (!spoilerLater.Contains(pin.Id) && !IsLater(pin)) { later.Add(pin); spoilerLater.Add(pin.Id); }
                continue;
            }
            if (c == chapter && pin.Cat <= 9)
            {
                // finished stays done for good, so it is not kept on this option's own list
                if (Finished(pin)) { if (spoilerLater.Remove(pin.Id)) unlater.Add(pin); spoilerDone.Remove(pin.Id); if (!IsDone(pin)) { complete.Add(pin); finished++; } continue; }
                if (notYet.Contains(pin))
                {
                    hidden++;
                    if (!spoilerLater.Contains(pin.Id) && !IsLater(pin)) { later.Add(pin); spoilerLater.Add(pin.Id); }
                    continue;
                }
            }
            if (spoilerLater.Remove(pin.Id)) unlater.Add(pin);
            if (c < chapter && pin.Cat != 17) { if (!spoilerDone.Contains(pin.Id) && !IsDone(pin)) { complete.Add(pin); spoilerDone.Add(pin.Id); } }
            else if (spoilerDone.Remove(pin.Id) && IsDone(pin)) uncomplete.Add(pin);
        }
        ChangeMarks(later, unlater, complete, uncomplete);
        SaveSpoiler();
        spoilerProgress = Progress(chapter);
        Log("Spoiler Proof, " + finished + " finished missions of this chapter marked");
        Log("Spoiler Proof, chapter index " + chapter + " (camp " + GInt(40 + 4283) + "): " + later.Count + " set to Later, " + unlater.Count + " revealed, " + complete.Count + " completed, " + uncomplete.Count + " taken back");
        CountMark(complete.Count); CountMark(-uncomplete.Count);
        if (announce || later.Count + unlater.Count + complete.Count + uncomplete.Count > 0)
        {
            string note = "Spoiler Proof, " + CatNames[chapter] + ": " + (complete.Count - finished) + " past and " + finished + " finished completed, " + hidden + " upcoming set to Later";
            // automatic runs are silent (they can happen mid-mission): the line only goes into the F7 report; switching it on in the menu still shows the toast
            if (!announce) AddReport(note);
            else ShowNotes(new List<string> { note }, Game.GameTime);
        }
    }

    void RestoreSpoiler()
    {
        if (!recordsReady) return;
        LoadSpoiler();
        var unlater = pins.FindAll(delegate (Pin p) { return spoilerLater.Contains(p.Id); });
        var uncomplete = pins.FindAll(delegate (Pin p) { return spoilerDone.Contains(p.Id) && IsDone(p); });
        ChangeMarks(new List<Pin>(), unlater, new List<Pin>(), uncomplete);
        spoilerLater.Clear(); spoilerDone.Clear(); SaveSpoiler();
        spoilerApplied = -1;
        Log("Spoiler Proof off: " + unlater.Count + " Later removed, " + uncomplete.Count + " completions taken back");
    }

    // runs once after loading and again when the chapter changes (checked every 5 s); the value must hold for 10 s (missions move it around)
    void PollSpoiler(int now)
    {
        if (!spoilerMode || !recordsReady || now < spoilerNext) return;
        spoilerNext = now + 5000;
        try
        {
            int chapter = ChapterNow();
            if (chapter != spoilerSeen) { spoilerSeen = chapter; spoilerSince = now; return; }
            if (chapter < 0 || now - spoilerSince < 10000) return;
            if (chapter != spoilerApplied) { ApplySpoiler(false); return; }
            string now_ = Progress(chapter);
            if (now_ != progressSeen) { progressSeen = now_; progressSince = now; return; }
            if (now_ != spoilerProgress && now - progressSince >= 6000 && !MissionRunning()) ApplySpoiler(false);
        }
        catch (Exception ex) { spoilerNext = now + 30000; Log("Spoiler poll error: " + ex.Message); }
    }

    // ---------- shacks: stay within shackRadius of the pin for shackHold seconds ----------
    int shackNext, shackStart = -1; string shackId;
    void PollShack(int now, Ped ped)
    {
        if (now < shackNext) return;
        shackNext = now + 250;
        try
        {
            if (ped == null || !ped.Exists() || ped.IsDead || Game.IsCutsceneActive) { shackStart = -1; return; }
            Pin pin = Nearest(ped.Position, shackRadius, shackVertical, delegate (Pin q) { return q.Cat == 23 && Eligible(q); });
            if (pin == null) { shackStart = -1; shackId = null; return; }
            if (shackId != pin.Id || shackStart < 0) { shackId = pin.Id; shackStart = now; return; }
            if (now - shackStart >= (int)(shackHold * 1000f)) { shackStart = -1; shackId = null; MarkDone(pin, "shack-dwell"); }
        }
        catch (Exception ex) { shackNext = now + 30000; Log("Shack poll error: " + ex.Message); }
    }

    // pins marked silently at load; shown together in one toast that says what they were
    readonly List<Pin> quietBatch = new List<Pin>();
    string BatchText()
    {
        if (quietBatch.Count == 0) return null;
        var byCat = new SortedDictionary<string, List<string>>();
        foreach (var p in quietBatch) { string c = (p.Cat >= 0 && p.Cat < CatNames.Length) ? CatNames[p.Cat] : "Other"; List<string> l; if (!byCat.TryGetValue(c, out l)) byCat[c] = l = new List<string>(); l.Add(ShownName(p)); }
        var sb = new StringBuilder("Already completed in this save, marked on the map (" + quietBatch.Count + "):");
        foreach (var kv in byCat) sb.Append("\n- " + kv.Key + " (" + kv.Value.Count + "): " + string.Join(", ", kv.Value.ToArray()));
        quietBatch.Clear();
        return sb.ToString();
    }

    // Legendary animals: a legendary animal is "done" once it is skinned. After a skin the game flags the carcass as fully looted,
    // so a dead animal within 10 m of the player whose model is a known legendary model AND is fully looted marks its pin.
    // Model names are guesses (<species>legendary_01 patterns); every dead ped near you is logged with its model so wrong guesses can be fixed.
    static readonly string[][] LegSpecies = {
        new[] { "Legendary Alligator", "alligator" }, new[] { "Legendary Beaver", "beaver" }, new[] { "Legendary Bharati Grizzly Bear", "bear", "bearblack", "grizzly" },
        new[] { "Legendary Big Horn Ram", "bighornram", "bighorn", "ram" }, new[] { "Legendary Boar", "boar" }, new[] { "Legendary Buck", "buck" },
        new[] { "Legendary Cougar", "cougar" }, new[] { "Legendary Coyote", "coyote" }, new[] { "Legendary Elk", "elk" }, new[] { "Legendary Fox", "fox" },
        new[] { "Legendary Moose", "moose" }, new[] { "Legendary Panther \"Giaguaro\"", "panther" }, new[] { "Legendary Pronghorn", "pronghorn" },
        new[] { "Legendary Tatanka Bison", "buffalo", "bison", "buffalotatanka", "buffalo_tatanka" }, new[] { "Legendary White Bison", "buffalo", "bison", "buffalowhite", "buffalo_white", "whitebison" },
        new[] { "Legendary Wolf", "wolf" } };
    Dictionary<uint, string> legModels;
    readonly HashSet<int> skinDone = new HashSet<int>();   // carcasses that already marked a pin (so unmarking / undo is not reverted by the same body)
    int skinNext;

    // A legendary animal has the same model as its ordinary species (except Tatanka and the Boar), but the game marks it with rarity 2
    // (ordinary animals report 0). Measured: legendary Bighorn Ram rarity 2 / ordinary ram 0; Tatanka and the trainer beaver also 2.
    // So: skinned (fully looted) carcass + rarity 2 + a species model + that species' legendary pin within LegRange metres => mark the pin.
    static readonly string[][] LegSpeciesModels = {
        new[] { "Legendary Alligator", "a_c_alligator_02", "a_c_alligator_01", "a_c_alligator_03" }, new[] { "Legendary Beaver", "a_c_beaver_01" },
        new[] { "Legendary Bharati Grizzly Bear", "a_c_bear_01" }, new[] { "Legendary Big Horn Ram", "a_c_bighornram_01" },
        new[] { "Legendary Boar", "a_c_boarlegendary_01", "a_c_boar_01" }, new[] { "Legendary Buck", "a_c_buck_01" },
        new[] { "Legendary Cougar", "a_c_cougar_01" }, new[] { "Legendary Coyote", "a_c_coyote_01" }, new[] { "Legendary Elk", "a_c_elk_01" },
        new[] { "Legendary Fox", "a_c_fox_01" }, new[] { "Legendary Moose", "a_c_moose_01" }, new[] { "Legendary Panther \"Giaguaro\"", "a_c_panther_01" },
        new[] { "Legendary Pronghorn", "a_c_pronghorn_01" }, new[] { "Legendary Tatanka Bison", "a_c_buffalo_tatanka_01" },
        new[] { "Legendary White Bison", "a_c_buffalo_01" }, new[] { "Legendary Wolf", "a_c_wolf", "a_c_wolf_medium", "a_c_wolf_small" } };
    const float LegRange = 350f;

    void BuildLegModels()
    {
        legModels = new Dictionary<uint, string>();
        foreach (var sp in LegSpeciesModels)
            for (int i = 1; i < sp.Length; i++) legModels[RDR2.Native.MISC.GET_HASH_KEY(sp[i])] = sp[0];
    }

    void PollAnimalSkin(int now, Ped ped)
    {
        if (now < skinNext) return;
        skinNext = now + 500;
        try
        {
            if (legModels == null) BuildLegModels();
            Vector3 pp = ped.Position;
            foreach (var o in World.GetAllPeds())
            {
                if (o == null || o.Handle == ped.Handle) continue;
                Vector3 op = o.Position;
                float dx = op.X - pp.X, dy = op.Y - pp.Y;
                if (dx * dx + dy * dy > 100f || Math.Abs(op.Z - pp.Z) > 6f) continue;
                if (!RDR2.Native.ENTITY.IS_ENTITY_DEAD(o.Handle)) continue;
                uint mh = RDR2.Native.ENTITY.GET_ENTITY_MODEL(o.Handle);
                bool looted = RDR2.Native.ENTITY._IS_ENTITY_FULLY_LOOTED(o.Handle);
                string pinName = null;
                uint at = RDR2.Native.ENTITY._GET_PED_ANIMAL_TYPE(o.Handle);
                int rar = RDR2.Native.FLOCK._GET_ANIMAL_RARITY(o.Handle);
                bool isLeg = rar == 2 && legModels.TryGetValue(mh, out pinName);
                if (isLeg && looted && !skinDone.Contains(o.Handle))
                {
                    string want = pinName;
                    Pin pn = pins.Find(delegate (Pin q) { return q.Cat == 18 && NormName(q.Name) == NormName(want); });
                    if (pn != null && Eligible(pn))
                    {
                        float px = pn.X - op.X, py = pn.Y - op.Y;
                        if (px * px + py * py <= LegRange * LegRange) { MarkDone(pn, "legendary-skinned"); skinDone.Add(o.Handle); }
                        else Log("Legendary skinned (" + want + ") but " + Math.Sqrt(px * px + py * py).ToString("0") + " m from its pin - not marked");
                    }
                }
            }
        }
        catch (Exception ex) { skinNext = now + 60000; Log("Animal skin error: " + ex.Message); }
    }

    void MarkDoneQuiet(Pin pin, string how)
    {
        quietBatch.Add(pin); CountMark(1);
        bool live = MemMarkDone(pin.Id);
        try { WriteDone(new List<string> { pin.Id }); } catch (Exception we) { Log("File write error: " + we.Message); }
        mine.Add(pin.Id);
        try { File.AppendAllText(minePath, pin.Id + "\r\n"); } catch { }
        Log("Marked " + pin.Id + " " + pin.Name + " [" + how + "]" + (live ? " (live)" : " (file only)"));
    }

    // ---------- UI panel ----------
    // Two panels: pin categories on the left (rows, scrollable), settings on the right (rowsL). Selection indexes settings first; Left/Right jump between panels.
    void BuildRows()
    {
        rowsL.Clear(); rows.Clear();
        rowsL.Add(new Row { Kind = 0, Label = "Live Tracking - as you play", Idx = 0 });
        rowsL.Add(new Row { Kind = 0, Label = "Catch Up - already done in save", Idx = 6 });
        rowsL.Add(new Row { Kind = 0, Label = "Clean Up - clear what is not done", Idx = 3 });
        rowsL.Add(new Row { Kind = 0, Label = "Treasure Hunt - next stage only", Idx = 7 });
        rowsL.Add(new Row { Kind = 0, Label = "Exotics - Later while regrowing", Idx = 8 });
        rowsL.Add(new Row { Kind = 0, Label = "Spoiler Proof - by chapter", Idx = 9 });
        rowsL.Add(new Row { Kind = 0, Label = "Manual mark key (" + string.Join(" / ", manualKeys) + ")", Idx = 2 });
        rowsL.Add(new Row { Kind = 0, Label = "On foot only", Idx = 4 });
        rowsL.Add(new Row { Kind = 0, Label = "Notifications", Idx = 5 });
        rowsL.Add(new Row { Kind = 5, Label = "UI size", Idx = 0 });
        rowsL.Add(new Row { Kind = 6, Label = "Controller combo", Idx = 0 });
        rows.Add(new Row { Kind = 3, Label = "Select all categories" });
        int g = -1;
        for (int c = 0; c < 36; c++)
        {
            if (GroupOf[c] != g) { g = GroupOf[c]; rows.Add(new Row { Kind = 1, Label = GroupNames[g], Idx = g }); }
            rows.Add(new Row { Kind = 2, Label = CatNames[c], Idx = c });
        }
    }

    Row RowAt(int g) { return g < rowsL.Count ? rowsL[g] : (g - rowsL.Count < rows.Count ? rows[g - rowsL.Count] : null); }

    bool RowOn(Row r)
    {
        if (r.Kind == 0) return r.Idx == 0 ? master : r.Idx == 6 ? catchUp : r.Idx == 7 ? huntMode : r.Idx == 8 ? exoticOn : r.Idx == 9 ? spoilerMode : r.Idx == 2 ? manualOn : r.Idx == 3 ? reverseUnmark : r.Idx == 4 ? onFootOnly : notify;
        if (r.Kind == 4) return unmarkCat[r.Idx];
        if (r.Kind == 5 || r.Kind == 6) return true;
        if (r.Kind == 2) return catOn[r.Idx];
        bool all = true;
        for (int c = 0; c < 36; c++) if ((r.Kind == 3 || GroupOf[c] == r.Idx) && !catOn[c]) all = false;
        return all;
    }

    void Toggle(Row r)
    {
        bool runReverse = false, runCatch = false;
        if (r.Kind == 0)
        {
            if (r.Idx == 0) master = !master;
            else if (r.Idx == 6) { catchUp = !catchUp; runCatch = catchUp; }
            else if (r.Idx == 9) { spoilerMode = !spoilerMode; if (spoilerMode) ApplySpoiler(true); else RestoreSpoiler(); }
            else if (r.Idx == 8) { exoticOn = !exoticOn; if (!exoticOn) RestoreExotic(); }
            else if (r.Idx == 7) { huntMode = !huntMode; if (huntMode) ApplyHunt(); else RestoreHunt(); if (notify) { toast = "Treasure Hunt " + (huntMode ? "on: later stages set to Later" : "off"); toastUntil = Game.GameTime + 2500; toastHint = false; } }
            else if (r.Idx == 2) manualOn = !manualOn;
            else if (r.Idx == 3) { reverseUnmark = !reverseUnmark; runReverse = reverseUnmark; }
            else if (r.Idx == 4) onFootOnly = !onFootOnly;
            else notify = !notify;
        }
        else if (r.Kind == 4) { unmarkCat[r.Idx] = !unmarkCat[r.Idx]; runReverse = reverseUnmark && unmarkCat[r.Idx]; }
        else if (r.Kind == 5) { uiSize = (uiSize + 1) % 3; ApplySize(); }
        else if (r.Kind == 6) NextPadCombo();
        else if (r.Kind == 2) { catOn[r.Idx] = !catOn[r.Idx]; if (r.Idx == 24) ApplyHunt(); }
        else
        {
            bool target = !RowOn(r);
            for (int c = 0; c < 36; c++) if (r.Kind == 3 || GroupOf[c] == r.Idx) catOn[c] = target;
        }
        SaveState();
        if (r.Kind >= 1 && r.Kind <= 3) ApplySpoiler(false);   // a category switched on catches up with the chapter
        if (runReverse) RunReverseNow();
        if (runCatch) RunCatchUpNow();
    }

    void RecountDone()
    {
        for (int i = 0; i < 36; i++) catDone[i] = 0;
        foreach (var p in pins) if (p.Cat >= 0 && p.Cat < 36 && IsDone(p)) catDone[p.Cat]++;
        lastCount = Game.GameTime;
    }

    float RowH { get { return 0.0225f * sz; } }
    float HeaderH { get { return 0.085f * sz; } }
    int VisibleRows() { return (int)((uiH - HeaderH - 0.03f) / RowH); }

    void Rect(float l, float t, float w, float h, int r, int g, int b, int a)
    {
        float x = uiRectCentered ? l + w / 2 : l, y = uiRectCentered ? t + h / 2 : t;
        RDR2.Native.GRAPHICS.DRAW_RECT(x, y, w, h, r, g, b, a, false, false);
    }
    void Text(string s, float x, float y, float scale, int r, int g, int b, int a, bool center)
    {
        // DrawText takes the top-left position; crude centring for the toast
        if (center) x -= s.Length * scale * 0.0111f / 2;
        RDR2.UI.Drawing.DrawText(s, x, y, scale, r, g, b, a);
    }

    float RightX() { return uiX + uiW + 0.008f; }

    void DrawFrame(float px, string title, string sub)
    {
        Rect(px, uiY, uiW, uiH, 8, 6, 5, 235);
        Rect(px, uiY, 0.0012f, uiH, 150, 125, 80, 255);
        Rect(px + uiW - 0.0012f, uiY, 0.0012f, uiH, 150, 125, 80, 255);
        Text(title, px + 0.012f, uiY + 0.008f, uiScale * 1.6f, 232, 215, 170, 255, false);
        Text(sub, px + 0.012f, uiY + 0.045f, uiScale * 0.9f, 220, 220, 220, 255, false);
        Rect(px + 0.008f, uiY + HeaderH - 0.006f, uiW - 0.016f, 0.0012f, 150, 125, 80, 255);
    }

    void DrawRow(float px, float y, Row r, bool hot, bool selected)
    {
        bool on = RowOn(r);
        float ind = r.Kind == 4 ? 0.014f : 0f;
        bool dim = r.Kind == 4 && !reverseUnmark;     // per-category Auto Unmark only matters while Auto Unmark is on
        if (hot || selected) Rect(px + 0.004f, y, uiW - 0.008f, RowH, 70, 55, 40, 140);
        if (r.Kind == 5) { Text("UI size: " + SizeNames[uiSize] + "   (click to change)", px + 0.016f, y + 0.0025f, uiScale, 214, 190, 120, 255, false); return; }
        if (r.Kind == 6) { Text("Controller mark: " + PadText(padCombo) + "   (click to change)", px + 0.016f, y + 0.0025f, uiScale, 214, 190, 120, 255, false); return; }
        float bx = (r.Kind == 1 || r.Kind == 3) ? px + 0.010f : px + 0.016f + ind;
        Rect(bx, y + 0.0045f * sz, 0.0075f * 0.56f * sz, 0.0135f * sz, on ? 200 : 75, on ? 35 : 75, on ? 35 : 75, 255);
        bool head = r.Kind == 1;
        string label = head ? "- " + r.Label : r.Label;
        float tx = px + (head ? 0.022f : 0.030f) + ind;
        if (head) Text(label, tx, y + 0.0025f, uiScale, 214, 190, 120, 255, false);
        else { int c = (on && !dim) ? 255 : 150; Text(label, tx, y + 0.0025f, uiScale, c, c, c, 255, false); }
        if (r.Kind == 2) Text(catDone[r.Idx] + "/" + catTotal[r.Idx], px + uiW - 0.04f, y + 0.0025f, uiScale, 214, 190, 120, 255, false);
        else if (r.Kind == 1)
        {
            int d = 0, t = 0; for (int c = 0; c < 36; c++) if (GroupOf[c] == r.Idx) { d += catDone[c]; t += catTotal[c]; }
            Text(d + "/" + t, px + uiW - 0.045f, y + 0.0025f, uiScale, 214, 190, 120, 255, false);
        }
    }

    void DrawPanel()
    {
        if (Game.GameTime - lastCount > 1000) RecountDone();
        float lx = RightX(), rx = uiX;   // lx = settings panel, rx = categories panel
        int totalDone = 0; foreach (var p in pins) if (IsDone(p)) totalDone++;
        DrawFrame(lx, "AUTO TRACKER", totalDone + " of " + pins.Count + " pins completed");
        DrawFrame(rx, "CATEGORIES", "choose what gets completed");

        float mx, my; bool haveMouse = Mouse(out mx, out my);
        for (int i = 0; i < rowsL.Count; i++)
        {
            float y = uiY + HeaderH + i * RowH;
            DrawRow(lx, y, rowsL[i], haveMouse && mx >= lx && mx <= lx + uiW && my >= y && my < y + RowH, sel == i);
        }
        int vis = VisibleRows();
        if (scroll > rows.Count - vis) scroll = rows.Count - vis; if (scroll < 0) scroll = 0;
        for (int i = 0; i < vis && scroll + i < rows.Count; i++)
        {
            float y = uiY + HeaderH + i * RowH;
            DrawRow(rx, y, rows[scroll + i], haveMouse && mx >= rx && mx <= rx + uiW && my >= y && my < y + RowH, sel == rowsL.Count + scroll + i);
        }
        if (rows.Count > vis)
        {
            float trackH = vis * RowH, th = trackH * vis / rows.Count, ty = uiY + HeaderH + (trackH - th) * scroll / Math.Max(1, rows.Count - vis);
            Rect(rx + uiW - 0.007f, uiY + HeaderH, 0.003f, trackH, 40, 35, 30, 255);
            Rect(rx + uiW - 0.007f, ty, 0.003f, th, 190, 165, 110, 255);
        }
        Text("Click / Up Down + Enter to toggle   " + toggleKey + " or Esc to close", rx + 0.008f, uiY + uiH - 0.022f, uiScale * 0.65f, 150, 150, 150, 255, false);
    }

    // The game font is proportional, so a fixed per-character width makes wide strings overflow the box.
    // Arial-style advance widths (1/1000 em) for ASCII 32..126; EmW = screen width of 1 em at text scale 1, calibrated in game.
    const float EmW = 0.0315f;
    static readonly short[] AdvW = {
        278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,
        556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
        1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,
        667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
        333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,
        556,556,333,500,278,556,500,722,500,500,500,334,260,334,584 };
    float TextW(string s, float scale)
    {
        int sum = 0;
        foreach (char ch in s) sum += (ch >= 32 && ch <= 126) ? AdvW[ch - 32] : 600;
        return sum / 1000f * EmW * scale;
    }
    void Frame(float l, float t, float w, float h)
    {
        Rect(l, t, w, h, 8, 6, 5, 235);                       // background
        Rect(l, t, w, 0.0016f, 150, 125, 80, 255);           // gold border, same as the panel
        Rect(l, t + h - 0.0016f, w, 0.0016f, 150, 125, 80, 255);
        Rect(l, t, 0.0009f, h, 150, 125, 80, 255);
        Rect(l + w - 0.0009f, t, 0.0009f, h, 150, 125, 80, 255);
    }

    void DrawToast(string msg)
    {
        float scale = 0.45f * sz, t = 0.088f, ty = t + 0.012f * sz;   // follows the UI size setting
        float tw = TextW(msg, scale), w = tw + 0.040f * sz, h = 0.052f * sz, l = 0.5f - w / 2;
        Frame(l, t, w, h);
        RDR2.UI.Drawing.DrawText(msg, 0.5f - tw / 2, ty, scale, 255, 235, 180, 255);
        if (toastHint)
        {
            string hint = "Press " + UndoHint() + " to undo";
            float hs = 0.30f * sz;
            float hw = TextW(hint, hs), bw = hw + 0.025f * sz, bh = 0.034f * sz, bl = 0.5f - bw / 2, bt = t + h + 0.004f;
            Frame(bl, bt, bw, bh);
            RDR2.UI.Drawing.DrawText(hint, 0.5f - hw / 2, bt + 0.0065f * sz, hs, 200, 200, 200, 255);
        }
        if (toastExtra != null && (object)toast == (object)toastExtraOwner)
            for (int k = 0; k < toastExtra.Length; k++)
            {
                float ey = ty + (k + 1) * 0.064f * sz, etw = TextW(toastExtra[k], scale), ew = etw + 0.040f * sz;
                Frame(0.5f - ew / 2, ey - 0.012f * sz, ew, h);
                RDR2.UI.Drawing.DrawText(toastExtra[k], 0.5f - etw / 2, ey, scale, 255, 235, 180, 255);
            }
    }

    // ---------- mouse wheel ----------
    // A Windows mouse hook never received events from the game's thread, so the wheel is read as game controls instead
    // (the controls are disabled while our window is open, so the disabled variant is polled). The first control that fires is logged.
    static readonly string[] WheelNames = { "INPUT_CURSOR_SCROLL_UP", "INPUT_CURSOR_SCROLL_DOWN", "INPUT_SELECT_PREV_WEAPON", "INPUT_SELECT_NEXT_WEAPON", "INPUT_PREV_WEAPON", "INPUT_NEXT_WEAPON" };   // even index = wheel up
    uint[] wheelHash; bool wheelLogged, wheelInvert; int wheelRem;
    int WheelSteps()
    {
        int steps = 0;
        try
        {
            if (wheelHash == null) { wheelHash = new uint[WheelNames.Length]; for (int i = 0; i < WheelNames.Length; i++) wheelHash[i] = RDR2.Native.MISC.GET_HASH_KEY(WheelNames[i]); }
            for (int i = 0; i < wheelHash.Length; i++)
                if (RDR2.Native.PAD.IS_DISABLED_CONTROL_JUST_PRESSED(0, wheelHash[i]))
                {
                    steps += (i % 2 == 0) != wheelInvert ? -1 : 1;
                    if (!wheelLogged) { wheelLogged = true; Log("Mouse wheel works via " + WheelNames[i]); }
                }
        }
        catch (Exception e) { if (!wheelLogged) { wheelLogged = true; Log("Mouse wheel error: " + e.Message); } }
        return -steps;   // positive = wheel up (callers subtract)
    }

    // ---------- report popup (F7) ----------
    readonly List<string> report = new List<string>();
    readonly List<string> repLines = new List<string>();
    int batchM, batchU, batchEnd, sessM, sessU, repScroll;
    bool repOpen, repPaused, prevClickR;
    float rL, rT, rW, rH, bL, bT, bW, bH, repLineH, repTs; int repVis;

    void AddReport(string line) { report.Add(DateTime.Now.ToString("HH:mm") + "  " + line); }
    void CountMark(int n)
    {
        if (batchEnd != 0 && Game.GameTime > batchEnd) { batchM = batchU = 0; batchEnd = 0; }
        if (n > 0) { batchM += n; sessM += n; } else if (n < 0) { batchU -= n; sessU -= n; }
    }

    // our boxes overlapped the minimap and flickered against it: hide the radar/HUD while a window of ours is up and draw on top
    bool OverlayBlocked()
    {
        if (uiOpen || repOpen) return false;
        try
        {
            if (RDR2.Native.HUD.IS_PAUSE_MENU_ACTIVE()) return true;
            if (RDR2.Native.HUD.IS_HUD_HIDDEN()) return true;
            if (!RDR2.Native.CAM.IS_GAMEPLAY_CAM_RENDERING()) return true;
        }
        catch { }
        return false;
    }

    // draw order 7 lets our boxes show, but left set it breaks the journal pages: set it only while we draw, then put it back
    void SetOrder() { if (orderSet) return; try { RDR2.Native.GRAPHICS.SET_SCRIPT_GFX_DRAW_ORDER(7); orderSet = true; } catch { } }
    void ResetOrder() { if (!orderSet) return; orderSet = false; try { RDR2.Native.GRAPHICS.SET_SCRIPT_GFX_DRAW_ORDER(4); } catch { } }

    void PrepareOverlay()
    {
        SetOrder();
    }

    void PauseGame(bool on)
    {
        // time scale 0 freezes the world but keeps this script ticking, so the window can always be closed
        try { if (on != repPaused) { RDR2.Native.MISC.SET_TIME_SCALE(on ? 0f : 1f); repPaused = on; } }
        catch (Exception e) { Log("Pause error: " + e.Message); }
    }

    void OpenReport()
    {
        repOpen = true; repScroll = 0; prevClickR = true;
        RepGeom();
        repLines.Clear();
        repLines.Add("This session: " + sessM + " markers marked, " + sessU + " unmarked");
        repLines.Add("");
        if (report.Count == 0) repLines.Add("Nothing to report yet.");
        foreach (var l in report) Wrap(l, repTs, rW - 0.04f, repLines);
        PauseGame(true);
    }
    void CloseReport() { repOpen = false; PauseGame(false); }

    void Wrap(string s, float scale, float maxW, List<string> outp)
    {
        string cur = "";
        foreach (var w in s.Split(' '))
        {
            string t = cur.Length == 0 ? w : cur + " " + w;
            if (cur.Length > 0 && TextW(t, scale) > maxW) { outp.Add(cur); cur = "    " + w; } else cur = t;
        }
        if (cur.Length > 0) outp.Add(cur);
    }

    void RepGeom()
    {
        rW = 0.54f * (0.9f + 0.1f * sz); rH = 0.72f; rL = 0.5f - rW / 2; rT = 0.5f - rH / 2;
        repTs = uiScale * 1.1f; repLineH = RowH * 1.1f;
        bW = 0.10f * sz; bH = 0.04f * sz; bL = 0.5f - bW / 2; bT = rT + rH - bH - 0.015f;
        repVis = (int)((bT - 0.01f - (rT + 0.075f)) / repLineH);
    }

    void DrawReport()
    {
        RepGeom();
        Rect(0f, 0f, 1f, 1f, 0, 0, 0, 150);
        Frame(rL, rT, rW, rH);
        Text("AUTO TRACKER - REPORT", rL + 0.015f, rT + 0.012f, uiScale * 1.6f, 232, 215, 170, 255, false);
        Rect(rL + 0.01f, rT + 0.062f, rW - 0.02f, 0.0012f, 150, 125, 80, 255);
        if (repScroll > repLines.Count - repVis) repScroll = repLines.Count - repVis; if (repScroll < 0) repScroll = 0;
        for (int i = 0; i < repVis && repScroll + i < repLines.Count; i++)
            Text(repLines[repScroll + i], rL + 0.02f, rT + 0.075f + i * repLineH, repTs, 235, 235, 235, 255, false);
        if (repLines.Count > repVis)
        {
            float trackH = repVis * repLineH, th = trackH * repVis / repLines.Count, ty = rT + 0.075f + (trackH - th) * repScroll / Math.Max(1, repLines.Count - repVis);
            Rect(rL + rW - 0.014f, rT + 0.075f, 0.003f, trackH, 40, 35, 30, 255);
            Rect(rL + rW - 0.014f, ty, 0.003f, th, 190, 165, 110, 255);
        }
        float mx, my; bool hot = Mouse(out mx, out my) && mx >= bL && mx <= bL + bW && my >= bT && my <= bT + bH;
        Rect(bL, bT, bW, bH, hot ? 110 : 70, hot ? 85 : 55, hot ? 55 : 40, 255);
        Text("OK", 0.5f - TextW("OK", uiScale * 1.3f) / 2, bT + bH * 0.18f, uiScale * 1.3f, 255, 235, 180, 255, false);
        Text("Wheel / Up Down to scroll    Enter, Esc or " + reportKey + " to close", rL + 0.015f, bT + bH * 0.25f, uiScale * 0.7f, 150, 150, 150, 255, false);
    }

    void HandleReport()
    {
        Game.DisableAllControlsThisFrame();
        try { RDR2.UI.Hud.ShowCursorThisFrame(); } catch { }
        if (KeyEdge((int)Keys.Up)) repScroll--;
        if (KeyEdge((int)Keys.Down)) repScroll++;
        if (KeyEdge((int)Keys.PageUp)) repScroll -= repVis;
        if (KeyEdge((int)Keys.PageDown)) repScroll += repVis;
        repScroll -= WheelSteps() * 3;
        if (KeyEdge((int)Keys.Enter) || KeyEdge((int)Keys.Space)) { CloseReport(); return; }
        bool click = KeyHeld(0x01);
        if (click && !prevClickR)
        {
            float mx, my;
            if (Mouse(out mx, out my) && mx >= bL && mx <= bL + bW && my >= bT && my <= bT + bH) { prevClickR = click; CloseReport(); return; }
        }
        prevClickR = click;
    }

    bool Mouse(out float mx, out float my)
    {
        mx = my = 0;
        try
        {
            if (gameWnd == IntPtr.Zero) gameWnd = Process.GetCurrentProcess().MainWindowHandle;
            PT p; if (!GetCursorPos(out p)) return false;
            ScreenToClient(gameWnd, ref p);
            RC rc; if (!GetClientRect(gameWnd, out rc) || rc.R <= 0 || rc.B <= 0) return false;
            mx = (float)p.X / rc.R; my = (float)p.Y / rc.B;
            return true;
        }
        catch { return false; }
    }

    void HandleUi()
    {
        Game.DisableAllControlsThisFrame();
        try { RDR2.UI.Hud.ShowCursorThisFrame(); } catch { }
        int vis = VisibleRows(), total = rowsL.Count + rows.Count;
        // keys
        if (KeyEdge((int)Keys.Up)) { sel = Math.Max(0, sel - 1); int ri = sel - rowsL.Count; if (ri >= 0 && ri < scroll) scroll = ri; }
        if (KeyEdge((int)Keys.Down)) { sel = Math.Min(total - 1, sel + 1); int ri = sel - rowsL.Count; if (ri >= scroll + vis) scroll = ri - vis + 1; }
        if (KeyEdge((int)Keys.Left)) sel = rowsL.Count + scroll;   // categories
        if (KeyEdge((int)Keys.Right)) sel = 0;                      // settings
        if (KeyEdge((int)Keys.PageUp)) scroll -= vis;
        if (KeyEdge((int)Keys.PageDown)) scroll += vis;
        scroll -= WheelSteps() * 3;
        if (KeyEdge((int)Keys.Enter) || KeyEdge((int)Keys.Space)) { Row sr = RowAt(sel); if (sr != null) Toggle(sr); RecountDone(); }
        if (scroll > rows.Count - vis) scroll = rows.Count - vis; if (scroll < 0) scroll = 0;
        // mouse click
        bool click = KeyHeld(0x01);
        if (click && !prevClick)
        {
            float mx, my;
            if (Mouse(out mx, out my) && my >= uiY + HeaderH)
            {
                int i = (int)((my - uiY - HeaderH) / RowH);
                if (mx >= RightX() && mx <= RightX() + uiW) { if (i >= 0 && i < rowsL.Count) { sel = i; Toggle(rowsL[i]); } }
                else if (mx >= uiX && mx <= uiX + uiW - 0.016f)   // right edge = scroll bar: clicks there do nothing
                    { if (i >= 0 && i < vis && scroll + i < rows.Count) { sel = rowsL.Count + scroll + i; Toggle(rows[scroll + i]); } }
            }
        }
        prevClick = click;
    }
}

