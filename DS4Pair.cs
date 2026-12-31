// For a DualShock 4 that forgets its Bluetooth host when it powers off.
// This writes the pairing that Windows already holds back to the controller when it is plugged in over USB.
//   DS4Pair.exe        tray icon, runs as the user, waits for the controller and starts the task below
//   DS4Pair.exe write  scheduled task "DS4Pair", runs as SYSTEM for a moment: only SYSTEM can read the Bluetooth link keys
// The key is never logged.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

static class DS4Pair
{
    const int VendorId = 0x054C, ProductId = 0x09CC; // DualShock 4, second model (CUH-ZCT2)
    const string UsbId = "vid_054c&pid_09cc";
    const string Bluetooth = @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\";
    const int FeatureLength = 64;
    // The tray reads these lines from the log. Each "write" run ends with one Result line.
    public const string Writing = "writing the pairing", Result = "result ";
    public const int Restored = 0, Failed = 1, NoController = 2, OtherHost = 3, Incomplete = 4;

    public static readonly string LogFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DS4Pair.log");

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "write") return Write();
        bool first;
        using (new Mutex(true, @"Local\DS4PairTray", out first))
            if (first) Tray.Run();
        return 0;
    }

    public static long LogLength() { return File.Exists(LogFile) ? new FileInfo(LogFile).Length : 0; }

    public static string LogSince(long offset)
    {
        try
        {
            using (var file = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (file.Length >= offset) file.Position = offset; // shorter: the writer started a new log
                return new StreamReader(file).ReadToEnd();
            }
        }
        catch (IOException) { return ""; } // the writer is replacing or using the log, the caller reads again
    }

    static int Write()
    {
        if (LogLength() > 100000) try { File.Delete(LogFile); } catch (Exception) { }
        int result = Failed;
        Guid hid;
        HidD_GetHidGuid(out hid);
        // The controller often fails its first read after it is plugged in.
        var clock = Stopwatch.StartNew();
        for (int attempt = 1; clock.ElapsedMilliseconds < 20000; attempt++)
        {
            try
            {
                result = Restore(hid);
                if (attempt > 1 && result == NoController) result = Failed; // unplugged before the write was complete
                break;
            }
            catch (Exception e) { Log("attempt " + attempt + " failed: " + e.Message); Thread.Sleep(1000); }
        }
        Log(Result + result);
        return result;
    }

    public static bool IsController(string path) { return path.IndexOf(UsbId, StringComparison.OrdinalIgnoreCase) >= 0; }

    static int Restore(Guid hid)
    {
        int result = NoController;
        Exception error = null;
        foreach (string path in HidPaths(hid))
        {
            if (!IsController(path)) continue;
            try
            {
                int one = RestoreOne(path);
                if (result == NoController || one == Failed || (one == Incomplete && result != Failed) || (one == Restored && result == OtherHost)) result = one;
            }
            catch (Exception e) { error = e; } // the other controllers still get their turn
        }
        if (error != null) throw error;
        if (result == NoController) Log("no controller on USB");
        return result;
    }

    static int RestoreOne(string path)
    {
        using (SafeFileHandle device = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (device.IsInvalid) throw new IOException("cannot open the controller, error " + Marshal.GetLastWin32Error());
            byte[] info = Pairing(device);
            string host = Address(info, 10), adapter = Adapter();
            // A controller that forgot its host reports zeros. Any other address is a PS4 or another PC, and that pairing must survive a charge here.
            // If the address is already correct, write again: the key cannot be read back, and an earlier write may have stopped before the commit.
            if (host != "000000000000" && host != adapter) { Log("this controller is paired with another device, nothing changed"); return OtherHost; }

            string controller = Address(info, 1);
            byte[] key = LinkKey(controller, adapter);
            if (key == null) { Log("Windows has no DualShock 4 pairing for this controller. Pair it once over Bluetooth (hold Share + PS)"); return Failed; }

            var pair = new byte[FeatureLength];
            try
            {
                Log(Writing);
                pair[0] = 0x13; // host address (little-endian) + link key
                for (int i = 0; i < 6; i++) pair[1 + i] = Convert.ToByte(adapter.Substring(10 - 2 * i, 2), 16);
                key.CopyTo(pair, 7);
                Send(device, pair);
            }
            finally { Array.Clear(pair, 0, pair.Length); Array.Clear(key, 0, key.Length); }

            var commit = new byte[FeatureLength];
            commit[0] = 0x14;
            commit[1] = 2;
            Send(device, commit);

            Thread.Sleep(500);
            if (Address(Pairing(device), 10) != adapter) throw new IOException("the controller did not keep the address");
            if (HasInputDevice(controller)) { Log("pairing restored"); return Restored; }
            Log("address written, but Windows has no Bluetooth input device for this controller, so PS will not work. Remove it in the Bluetooth settings, wait 15 seconds, then pair it again (hold Share + PS)");
            return Incomplete;
        }
    }

    static byte[] Pairing(SafeFileHandle device)
    {
        var report = new byte[FeatureLength];
        report[0] = 0x12; // 1-6: own address, 10-15: host address
        if (!HidD_GetFeature(device, report, report.Length)) throw new IOException("report 0x12 failed, error " + Marshal.GetLastWin32Error());
        return report;
    }

    static void Send(SafeFileHandle device, byte[] report)
    {
        if (!HidD_SetFeature(device, report, report.Length)) throw new IOException("report 0x" + report[0].ToString("X2") + " failed, error " + Marshal.GetLastWin32Error());
    }

    // The controller reports its own address, so a fake USB device could claim the address of any paired device, such as a keyboard.
    // Windows must know the address as a DualShock 4, or the key stays here.
    static byte[] LinkKey(string controller, string adapter)
    {
        using (RegistryKey device = Registry.LocalMachine.OpenSubKey(Bluetooth + @"Devices\" + controller))
            if (device == null || !VendorId.Equals(device.GetValue("VID")) || !ProductId.Equals(device.GetValue("PID"))) return null;
        using (RegistryKey keys = Registry.LocalMachine.OpenSubKey(Bluetooth + @"Keys\" + adapter))
        {
            var key = keys == null ? null : keys.GetValue(controller) as byte[];
            return key != null && key.Length == 16 ? key : null;
        }
    }

    // Windows can save the key but not create the HID service (UUID 0x1124) that carries the buttons and sticks.
    // Its entry stays in the registry while the controller is off, and goes away when the pairing is removed.
    static bool HasInputDevice(string controller)
    {
        using (RegistryKey services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHENUM"))
        {
            if (services == null) return false;
            foreach (string service in services.GetSubKeyNames())
            {
                if (!service.StartsWith("{00001124-", StringComparison.OrdinalIgnoreCase)) continue;
                using (RegistryKey devices = services.OpenSubKey(service))
                    foreach (string device in devices == null ? new string[0] : devices.GetSubKeyNames()) // null: removed since the listing
                        if (device.IndexOf(controller, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }
    }

    // The Bluetooth adapter in use. Windows keeps the keys of adapters that are gone, so the registry alone cannot tell.
    static string Adapter()
    {
        int size = 4; // BLUETOOTH_FIND_RADIO_PARAMS holds only its own size
        SafeFileHandle radio;
        IntPtr find = BluetoothFindFirstRadio(ref size, out radio);
        if (find == IntPtr.Zero) throw new IOException("no Bluetooth adapter, is Bluetooth on? Error " + Marshal.GetLastWin32Error());
        BluetoothFindRadioClose(find);
        using (radio)
        {
            var info = new byte[520]; // BLUETOOTH_RADIO_INFO: size at 0, address at 8
            BitConverter.GetBytes(info.Length).CopyTo(info, 0);
            int error = BluetoothGetRadioInfo(radio, info);
            if (error != 0) throw new IOException("cannot read the Bluetooth adapter, error " + error);
            return Address(info, 8);
        }
    }

    static string Address(byte[] report, int offset)
    {
        string text = "";
        for (int i = 5; i >= 0; i--) text += report[offset + i].ToString("x2");
        return text;
    }

    static string[] HidPaths(Guid hid)
    {
        int length;
        int error = CM_Get_Device_Interface_List_SizeW(out length, ref hid, null, 0);
        var buffer = new char[length];
        if (error == 0) error = CM_Get_Device_Interface_ListW(ref hid, null, buffer, length, 0);
        if (error != 0) throw new IOException("cannot list the HID devices, error " + error); // also when the list grows between the calls
        return new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
    }

    static void Log(string message)
    {
        try
        {
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + message + Environment.NewLine);
        }
        catch (Exception) { } // a full or locked log must not stop the program
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid guid, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string id, char[] buffer, int length, int flags);
    [DllImport("bthprops.cpl", SetLastError = true)] static extern IntPtr BluetoothFindFirstRadio(ref int parameters, out SafeFileHandle radio);
    [DllImport("bthprops.cpl")] static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport("bthprops.cpl")] static extern int BluetoothGetRadioInfo(SafeFileHandle radio, byte[] info);
    [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetFeature(SafeFileHandle device, byte[] report, int length);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_SetFeature(SafeFileHandle device, byte[] report, int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}

// The tray icon. It has its own class, so the SYSTEM run never creates icons.
static class Tray
{
    static readonly AutoResetEvent Arrived = new AutoResetEvent(true); // true: handle a controller that is already plugged in
    static readonly NotifyCallback Callback = OnDeviceChange;          // static, so the GC cannot collect it
    static readonly Icon Idle = Draw(Color.Green, "\uE7FC"), Busy = Draw(Color.DarkOrange, "\uE895"), Error = Draw(Color.Red, "\uE711"); // gamepad, sync, cross
    static readonly NotifyIcon Notify = new NotifyIcon();
    static SynchronizationContext ui;

    public static void Run()
    {
        Application.EnableVisualStyles();
        ui = new WindowsFormsSynchronizationContext();
        Notify.ContextMenuStrip = new ContextMenuStrip();
        Notify.ContextMenuStrip.Items.Add("Open the log", null, delegate { Process.Start("notepad.exe", "\"" + DS4Pair.LogFile + "\""); });
        Notify.ContextMenuStrip.Items.Add("Quit", null, delegate { Application.Exit(); });
        Show(Idle, "running");
        Notify.Visible = true;

        Guid hid;
        DS4Pair.HidD_GetHidGuid(out hid);
        var filter = new NotifyFilter { Size = Marshal.SizeOf(typeof(NotifyFilter)), ClassGuid = hid };
        IntPtr registration;
        int error = CM_Register_Notification(ref filter, IntPtr.Zero, Callback, out registration);
        if (error != 0) Show(Error, "cannot watch for the controller, error " + error);
        else new Thread(Watch) { IsBackground = true }.Start();

        Application.Run();
        Notify.Visible = false; // without this, the icon stays until the mouse moves over it
    }

    static int OnDeviceChange(IntPtr registration, IntPtr context, int action, IntPtr data, int size)
    {
        // Action 0 is an interface arrival. The interface path is at offset 24 of CM_NOTIFY_EVENT_DATA.
        if (action == 0 && DS4Pair.IsController(Marshal.PtrToStringUni(data + 24))) Arrived.Set();
        return 0;
    }

    static void Watch()
    {
        while (true)
        {
            Arrived.WaitOne();
            try
            {
                int result = RunWriteTask();
                if (result == DS4Pair.Restored) Show(Idle, "running, address written " + DateTime.Now.ToString("HH:mm"), "Address written. Unplug the controller and press PS.");
                else if (result == DS4Pair.OtherHost) Show(Idle, "running", "Nothing changed: this controller is paired with another device.");
                else if (result == DS4Pair.Incomplete) Show(Error, "re-pair needed", "Windows did not finish this pairing. Remove the controller in the Bluetooth settings, wait 15 seconds, then pair it again.");
                else if (result != DS4Pair.NoController) Show(Error, "failed, see the log", "The address was not written. Right-click the icon and open the log.");
            }
            catch (Exception e) { Show(Error, "the write task did not work", e.Message); }
        }
    }

    static int RunWriteTask()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        service.Connect();
        dynamic task = service.GetFolder("\\").GetTask("DS4Pair");
        long before = DS4Pair.LogLength();
        task.Run(null);

        var clock = Stopwatch.StartNew();
        bool busy = false;
        while (clock.ElapsedMilliseconds < 70000) // Windows stops the task after 60 seconds
        {
            string log = DS4Pair.LogSince(before);
            if (!busy && log.Contains(DS4Pair.Writing)) { busy = true; Show(Busy, "writing the address"); }
            int end = log.IndexOf(DS4Pair.Result);
            if (end >= 0 && log.EndsWith("\n"))
            {
                if (busy) Thread.Sleep(5000); // the write is too short to see otherwise
                return log[end + DS4Pair.Result.Length] - '0';
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("The write task did not report a result. See the log.");
    }

    static void Show(Icon icon, string status, string balloon = null)
    {
        ui.Post(delegate
        {
            string text = "DS4Pair: " + status;
            Notify.Icon = icon;
            Notify.Text = text.Length > 63 ? text.Substring(0, 63) : text; // NotifyIcon limit
            if (balloon != null) Notify.ShowBalloonTip(5000, "DS4Pair", balloon, icon == Error ? ToolTipIcon.Error : ToolTipIcon.Info);
        }, null);
    }

    static Icon Draw(Color color, string symbol)
    {
        using (var bitmap = new Bitmap(32, 32))
        using (Graphics g = Graphics.FromImage(bitmap))
        using (var font = new Font("Segoe MDL2 Assets", 24, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(color))
        using (var center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.FillEllipse(brush, 0, 0, 31, 31);
            g.DrawString(symbol, font, Brushes.White, 16, 17, center);
            return Icon.FromHandle(bitmap.GetHicon());
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int NotifyCallback(IntPtr registration, IntPtr context, int action, IntPtr data, int size);

    [StructLayout(LayoutKind.Sequential, Size = 416)] // CM_NOTIFY_FILTER; the union is WCHAR[200]
    struct NotifyFilter { public int Size, Flags, FilterType, Reserved; public Guid ClassGuid; }

    [DllImport("cfgmgr32.dll")] static extern int CM_Register_Notification(ref NotifyFilter filter, IntPtr context, NotifyCallback callback, out IntPtr registration);
}
