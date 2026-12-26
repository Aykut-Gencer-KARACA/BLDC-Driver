using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Drawing;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: System.Reflection.AssemblyTitle("BLDC ESC")]
[assembly: System.Reflection.AssemblyProduct("BLDC ESC")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace BldcEsc
{
    static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);
        public static void NoInherit(Socket s) { try { SetHandleInformation(s.Handle, 1, 0); } catch { } }

        public const int DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct USB_INTERFACE_DESCRIPTOR
        {
            public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints,
                        bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINUSB_PIPE_INFORMATION { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr h, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr h, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr d);
        [DllImport("setupapi.dll")]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Initialize(SafeFileHandle f, out IntPtr h);
        [DllImport("winusb.dll")]
        public static extern bool WinUsb_Free(IntPtr h);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_QueryInterfaceSettings(IntPtr h, byte alt, out USB_INTERFACE_DESCRIPTOR d);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_QueryPipe(IntPtr h, byte alt, byte idx, out WINUSB_PIPE_INFORMATION p);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_SetPipePolicy(IntPtr h, byte pipe, uint type, uint len, ref uint val);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_WritePipe(IntPtr h, byte pipe, byte[] buf, int len, out int done, IntPtr ov);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_ReadPipe(IntPtr h, byte pipe, byte[] buf, int len, out int done, IntPtr ov);
        [DllImport("winusb.dll")]
        public static extern bool WinUsb_AbortPipe(IntPtr h, byte pipe);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_Device_ID_List_SizeW(out int len, string filter, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_Device_ID_ListW(string filter, char[] buf, int len, int flags);

    }

    static class Driver
    {
        static readonly string[] Files = { "stlink_dbg_winusb.inf", "STLinkDbgWinUSB_x64.cat", "stlink_bridge_winusb.inf", "STLinkBridgeWinUSB_x64.cat",
            "stlink_vcp.inf", "STLinkVCP_x64.cat", "amd64__WdfCoInstaller01009.dll", "amd64__WinUSBCoInstaller2.dll" };
        static string Pnputil
        {
            get
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string sysnative = Path.Combine(win, @"Sysnative\pnputil.exe");
                if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess && File.Exists(sysnative)) return sysnative;
                return Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            }
        }

        static List<string> Published(out int rc)
        {
            string o;
            rc = Pnp("/enum-drivers", out o);
            var list = new List<string>();
            foreach (var block in Regex.Split(o.Replace("\r", ""), @"\n\s*\n"))
            {
                bool ours = false;
                foreach (var n in StPackages) if (block.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) ours = true;
                if (!ours) continue;
                var m = Regex.Match(block, @"oem\d+\.inf", RegexOptions.IgnoreCase);
                if (m.Success) list.Add(m.Value);
            }
            return list;
        }

        static readonly string[] StPackages = { "stlink_dbg_winusb.inf", "stlink_bridge_winusb.inf", "stlink_vcp.inf" };

        public static bool AnyInStore()
        {
            try
            {
                string repo = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
                foreach (var n in StPackages) if (Directory.GetDirectories(repo, n + "_*").Length > 0) return true;
                return false;
            }
            catch { return false; }
        }

        public static bool InStore()
        {
            try
            {
                string repo = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
                return Directory.GetDirectories(repo, "stlink_dbg_winusb.inf_*").Length > 0;
            }
            catch { return false; }
        }

        public static bool DevicePresent()
        {
            try
            {
                int len;
                if (Native.CM_Get_Device_ID_List_SizeW(out len, "USB", 0x101) != 0) return false;
                var buf = new char[len];
                if (Native.CM_Get_Device_ID_ListW("USB", buf, len, 0x101) != 0) return false;
                string ids = new string(buf).ToUpperInvariant();
                return Regex.IsMatch(ids, @"VID_0483&PID_37[45][0-9A-F]");
            }
            catch { return false; }
        }

        public static int RunElevated(string arg)
        {
            try
            {
                var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, arg)
                { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; }
            }
            catch (System.ComponentModel.Win32Exception) { return -2; }
        }

        static int Pnp(string args, out string output)
        {
            var psi = new ProcessStartInfo(Pnputil, args) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        public static int Install()
        {
            CleanTemp();
            string dir = Path.Combine(Path.GetTempPath(), "bldc-esc-driver-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "amd64"));
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                foreach (var f in Files)
                {
                    using (var rs = asm.GetManifestResourceStream(f + ".gz"))
                    using (var gz = new GZipStream(rs, CompressionMode.Decompress))
                    using (var fs = File.Create(Path.Combine(dir, f.Replace("__", "\\"))))
                        gz.CopyTo(fs);
                }
                int bad = 0;
                foreach (var f in Files)
                {
                    if (!f.EndsWith(".inf")) continue;
                    string o;
                    int rc = Pnp("/add-driver \"" + Path.Combine(dir, f) + "\" /install", out o);
                    if (rc != 0 && rc != 3010 && rc != 259 && bad == 0) bad = rc;
                }
                return bad;
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        static void CleanTemp()
        {
            try
            {
                foreach (var pattern in new[] { "bldc-esc-driver-*", "bldc-esc-surucu-*" })
                    foreach (var old in Directory.GetDirectories(Path.GetTempPath(), pattern))
                        try { Directory.Delete(old, true); } catch { }
            }
            catch { }
        }

        static void RemoveGhosts()
        {
            string o;
            Pnp("/enum-devices /disconnected", out o);
            foreach (Match m in Regex.Matches(o, @"USB\\VID_0483&PID_37[0-9A-F]{2}[^\s]*", RegexOptions.IgnoreCase))
            {
                string x;
                Pnp("/remove-device \"" + m.Value + "\"", out x);
            }
        }

        public static int Remove()
        {
            int rc = 0, enumRc;
            bool reboot = false;
            for (int pass = 0; pass < 3; pass++)
            {
                var pubs = Published(out enumRc);
                if (enumRc != 0 && enumRc != 3010) return enumRc;
                if (pubs.Count == 0) break;
                foreach (var inf in pubs)
                {
                    string x;
                    int r = Pnp("/delete-driver " + inf + " /uninstall /force", out x);
                    if (r == 3010) reboot = true;
                    else if (r != 0) rc = r;
                }
                Thread.Sleep(500);
            }
            RemoveGhosts();
            CleanTemp();
            if (Published(out enumRc).Count > 0) return rc != 0 ? rc : 1;
            if (rc != 0) return rc;
            return reboot ? 3010 : 0;
        }
    }

    class StLink : IDisposable
    {
        static Guid StGuid = new Guid("DBCE1CD9-A320-4B51-A365-A0C3F3C5FB29");
        static readonly string[] Pids = { "3748", "374a", "374b", "374d", "374e", "374f", "3752", "3753", "3754", "3755", "3757" };
        SafeFileHandle file;
        IntPtr usb;
        byte epIn, epOut;
        readonly object gate = new object();

        public static List<string> Find()
        {
            var list = new List<string>();
            IntPtr h = Native.SetupDiGetClassDevs(ref StGuid, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (h == new IntPtr(-1)) return list;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new Native.SP_DEVICE_INTERFACE_DATA();
                    d.cbSize = Marshal.SizeOf(d);
                    if (!Native.SetupDiEnumDeviceInterfaces(h, IntPtr.Zero, ref StGuid, i, ref d)) break;
                    int req;
                    Native.SetupDiGetDeviceInterfaceDetail(h, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (Native.SetupDiGetDeviceInterfaceDetail(h, ref d, buf, req, out req, IntPtr.Zero))
                        {
                            string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                            string low = path.ToLowerInvariant();
                            foreach (var p in Pids) if (low.Contains("vid_0483&pid_" + p)) { list.Add(path); break; }
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(h); }
            return list;
        }

        public static StLink Open()
        {
            Exception last = null;
            foreach (var path in Find())
            {
                var s = new StLink();
                try { s.Init(path); return s; }
                catch (Exception e) { last = e; s.Dispose(); }
            }
            if (last != null) throw last;
            return null;
        }

        void Init(string path)
        {
            file = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000080, IntPtr.Zero);
            if (file.IsInvalid) throw new Exception("ST-Link açılamadı (başka bir program kullanıyor olabilir: STM32CubeIDE, OpenOCD...)");
            if (!Native.WinUsb_Initialize(file, out usb)) throw new Exception("ST-Link sürücüsü açılamadı");
            Native.USB_INTERFACE_DESCRIPTOR d;
            Native.WinUsb_QueryInterfaceSettings(usb, 0, out d);
            byte firstIn = 0;
            for (byte i = 0; i < d.bNumEndpoints; i++)
            {
                Native.WINUSB_PIPE_INFORMATION p;
                if (!Native.WinUsb_QueryPipe(usb, 0, i, out p) || p.PipeType != 2) continue;
                if ((p.PipeId & 0x80) != 0) { if (firstIn == 0) firstIn = p.PipeId; if (p.PipeId == 0x81) epIn = p.PipeId; }
                else if (epOut == 0) epOut = p.PipeId;
            }
            if (epIn == 0) epIn = firstIn;
            if (epIn == 0 || epOut == 0) throw new Exception("ST-Link uç noktaları bulunamadı");
            uint ms = 1000;
            Native.WinUsb_SetPipePolicy(usb, epIn, 3, 4, ref ms);
            Native.WinUsb_SetPipePolicy(usb, epOut, 3, 4, ref ms);
            Drain();
            byte[] v = Raw(new byte[] { 0xF1 }, 6, null);
            int w = (v[0] << 8) | v[1];
            int ver = w >> 12, jtag = (w >> 6) & 0x3F;
            if (ver < 2 || ver > 3 || v[2] != 0x83 || v[3] != 0x04)
            {
                Drain();
                v = Raw(new byte[] { 0xF1 }, 6, null);
                w = (v[0] << 8) | v[1]; ver = w >> 12; jtag = (w >> 6) & 0x3F;
                if (ver < 2 || ver > 3 || v[2] != 0x83 || v[3] != 0x04)
                    throw new Exception("ST-Link takıldı: USB kablosunu bilgisayardan çıkarıp yeniden takın");
            }
            if (ver == 2 && jtag < 15) throw new Exception("ST-Link yazılımı çok eski (J" + jtag + "); STM32CubeProgrammer ile güncelleyin");
            byte mode = Raw(new byte[] { 0xF5 }, 2, null)[0];
            if (mode == 0x00) Raw(new byte[] { 0xF3, 0x07 }, 0, null);
            if (mode == 0x02) Raw(new byte[] { 0xF2, 0x21 }, 0, null);
            byte[] r = Raw(new byte[] { 0xF2, 0x30, 0xA3 }, 2, null);
            if (r[0] != 0x80) throw new Exception("SWD bağlantısı kurulamadı (kart besleniyor mu, SWD kablosu takılı mı?)");
            if (ver == 2 && jtag >= 22) Raw(new byte[] { 0xF2, 0x43, 0x00 }, 2, null);
            if (ver >= 3) Raw(new byte[] { 0xF2, 0x61, 0x00, 0x00, 0xE8, 0x03, 0x00, 0x00 }, 8, null);
        }

        void Drain()
        {
            uint t = 50, ms = 1000;
            Native.WinUsb_SetPipePolicy(usb, epIn, 3, 4, ref t);
            var junk = new byte[4096];
            int done;
            for (int i = 0; i < 32; i++)
                if (!Native.WinUsb_ReadPipe(usb, epIn, junk, junk.Length, out done, IntPtr.Zero) || done == 0) break;
            Native.WinUsb_SetPipePolicy(usb, epIn, 3, 4, ref ms);
        }

        byte[] Raw(byte[] cmd, int inLen, byte[] outData)
        {
            lock (gate)
            {
                if (usb == IntPtr.Zero) throw new Exception("ST-Link bağlantısı kapalı");
                var b = new byte[16];
                Array.Copy(cmd, b, cmd.Length);
                int done;
                if (!Native.WinUsb_WritePipe(usb, epOut, b, 16, out done, IntPtr.Zero)) throw new Exception("USB yazma hatası");
                if (outData != null && outData.Length > 0 && !Native.WinUsb_WritePipe(usb, epOut, outData, outData.Length, out done, IntPtr.Zero))
                    throw new Exception("USB yazma hatası");
                var res = new byte[inLen];
                int got = 0;
                while (got < inLen)
                {
                    var tmp = new byte[inLen - got];
                    if (!Native.WinUsb_ReadPipe(usb, epIn, tmp, tmp.Length, out done, IntPtr.Zero) || done == 0) throw new Exception("USB okuma hatası");
                    Array.Copy(tmp, 0, res, got, done);
                    got += done;
                }
                return res;
            }
        }

        void Status()
        {
            byte[] s = Raw(new byte[] { 0xF2, 0x3E }, 12, null);
            if (s[0] != 0x80) throw new Exception("SWD erişim hatası (0x" + s[0].ToString("x") + ")");
        }

        static byte[] Cmd(byte op, uint a, int n)
        {
            return new byte[] { 0xF2, op, (byte)a, (byte)(a >> 8), (byte)(a >> 16), (byte)(a >> 24), (byte)n, (byte)(n >> 8) };
        }

        public byte[] Read(uint addr, int len)
        {
            var res = new byte[len];
            int off = 0;
            while (off < len)
            {
                uint a = addr + (uint)off;
                int n = Math.Min(len - off, 1024 - (int)(a & 1023));
                byte[] part;
                lock (gate) { part = Raw(Cmd(0x07, a, n), n, null); Status(); }
                Array.Copy(part, 0, res, off, n);
                off += n;
            }
            return res;
        }

        public uint[] Read32(uint addr, int n)
        {
            byte[] b = Read(addr, n * 4);
            var w = new uint[n];
            for (int i = 0; i < n; i++) w[i] = BitConverter.ToUInt32(b, 4 * i);
            return w;
        }

        public void Write32(uint addr, params uint[] vals)
        {
            var d = new byte[vals.Length * 4];
            for (int i = 0; i < vals.Length; i++) BitConverter.GetBytes(vals[i]).CopyTo(d, 4 * i);
            int off = 0;
            while (off < d.Length)
            {
                uint a = addr + (uint)off;
                int n = Math.Min(d.Length - off, 1024 - (int)(a & 1023));
                var part = new byte[n];
                Array.Copy(d, off, part, 0, n);
                lock (gate) { Raw(Cmd(0x08, a, n), 0, part); Status(); }
                off += n;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (usb != IntPtr.Zero)
                {
                    try { Raw(new byte[] { 0xF2, 0x21 }, 0, null); } catch { }
                    Native.WinUsb_Free(usb);
                    usb = IntPtr.Zero;
                }
                if (file != null) { file.Dispose(); file = null; }
            }
        }
    }

    class FwImage
    {
        public const uint FlashBase = 0x08000000;
        public uint Base;
        public byte[] Data;
        public string Kind;

        public static FwImage Parse(byte[] f, string name)
        {
            if (f == null || f.Length == 0) throw new Exception("Dosya boş");
            string ext = (Path.GetExtension(name ?? "") ?? "").ToLowerInvariant();
            var segs = new List<KeyValuePair<uint, byte[]>>();
            string kind;
            if (f.Length >= 52 && f[0] == 0x7F && f[1] == 'E' && f[2] == 'L' && f[3] == 'F') { kind = "ELF"; Elf(f, segs); }
            else if (f[0] == ':' || ext == ".hex" || ext == ".ihex") { kind = "HEX"; Hex(f, segs); }
            else if (ext == ".bin") { kind = "BIN"; segs.Add(new KeyValuePair<uint, byte[]>(FlashBase, f)); }
            else throw new Exception("Dosya türü tanınmadı: .elf, .hex ya da .bin seçin");
            if (segs.Count == 0) throw new Exception("Dosyada yüklenecek veri yok");
            uint lo = uint.MaxValue, hi = 0;
            foreach (var s in segs) { lo = Math.Min(lo, s.Key); hi = Math.Max(hi, s.Key + (uint)s.Value.Length); }
            if (lo < FlashBase || hi > FlashBase + 0x100000)
                throw new Exception("Dosyada flash dışında bir adres var (0x" + lo.ToString("X8") + " - 0x" + hi.ToString("X8") + ")");
            lo &= ~3u; hi = (hi + 3) & ~3u;
            var img = new byte[hi - lo];
            for (int i = 0; i < img.Length; i++) img[i] = 0xFF;
            foreach (var s in segs) Array.Copy(s.Value, 0, img, s.Key - lo, s.Value.Length);
            var r = new FwImage { Base = lo, Data = img, Kind = kind };
            if (lo == FlashBase)
            {
                if (img.Length < 8) throw new Exception("Dosya çok kısa");
                uint sp = BitConverter.ToUInt32(img, 0), pc = BitConverter.ToUInt32(img, 4);
                bool spOk = (sp >= 0x20000000 && sp <= 0x20020000) || (sp >= 0x10000000 && sp <= 0x10010000);
                bool pcOk = (pc & 1) == 1 && (pc & ~1u) >= FlashBase && (pc & ~1u) < hi;
                if (!spOk || !pcOk) throw new Exception("Bu dosya geçerli bir STM32F4 programı gibi görünmüyor (vektör tablosu uymuyor)");
            }
            return r;
        }

        static void Elf(byte[] f, List<KeyValuePair<uint, byte[]>> segs)
        {
            if (f[4] != 1 || f[5] != 1) throw new Exception("ELF dosyası 32 bit little-endian değil");
            if (BitConverter.ToUInt16(f, 18) != 40) throw new Exception("ELF dosyası ARM için değil");
            uint phoff = BitConverter.ToUInt32(f, 28);
            int phentsize = BitConverter.ToUInt16(f, 42), phnum = BitConverter.ToUInt16(f, 44);
            for (int i = 0; i < phnum; i++)
            {
                long o = phoff + (long)i * phentsize;
                if (o + 32 > f.Length) throw new Exception("ELF dosyası bozuk");
                uint type = BitConverter.ToUInt32(f, (int)o), off = BitConverter.ToUInt32(f, (int)o + 4);
                uint paddr = BitConverter.ToUInt32(f, (int)o + 12), filesz = BitConverter.ToUInt32(f, (int)o + 16);
                if (type != 1 || filesz == 0) continue;
                if ((long)off + filesz > f.Length) throw new Exception("ELF dosyası bozuk");
                var d = new byte[filesz];
                Array.Copy(f, off, d, 0, filesz);
                segs.Add(new KeyValuePair<uint, byte[]>(paddr, d));
            }
        }

        static void Hex(byte[] f, List<KeyValuePair<uint, byte[]>> segs)
        {
            uint upper = 0; bool end = false;
            uint curAddr = 0; var cur = new MemoryStream();
            int lineNo = 0;
            foreach (var raw in Encoding.ASCII.GetString(f).Split('\n'))
            {
                lineNo++;
                string l = raw.Trim();
                if (l.Length == 0) continue;
                if (end) break;
                if (l[0] != ':' || l.Length < 11 || (l.Length & 1) == 0) throw new Exception("HEX dosyası bozuk (satır " + lineNo + ")");
                var b = new byte[(l.Length - 1) / 2];
                for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(l.Substring(1 + 2 * i, 2), 16);
                int n = b[0];
                if (b.Length != n + 5) throw new Exception("HEX dosyası bozuk (satır " + lineNo + ")");
                byte sum = 0; foreach (var x in b) sum += x;
                if (sum != 0) throw new Exception("HEX dosyasında sağlama hatası (satır " + lineNo + ")");
                int type = b[3];
                uint a = upper + (uint)((b[1] << 8) | b[2]);
                if (type == 0)
                {
                    if (cur.Length > 0 && a != curAddr + (uint)cur.Length) { segs.Add(new KeyValuePair<uint, byte[]>(curAddr, cur.ToArray())); cur = new MemoryStream(); }
                    if (cur.Length == 0) curAddr = a;
                    cur.Write(b, 4, n);
                }
                else if (type == 1) end = true;
                else if (type == 2) upper = (uint)((b[4] << 8) | b[5]) << 4;
                else if (type == 4) upper = (uint)((b[4] << 8) | b[5]) << 16;
                else if (type != 3 && type != 5) throw new Exception("HEX dosyasında bilinmeyen kayıt türü (satır " + lineNo + ")");
            }
            if (cur.Length > 0) segs.Add(new KeyValuePair<uint, byte[]>(curAddr, cur.ToArray()));
        }
    }

    static class Flasher
    {
        const uint DHCSR = 0xE000EDF0, DEMCR = 0xE000EDFC, AIRCR = 0xE000ED0C, DBG_IDCODE = 0xE0042000, DBG_APB1FZ = 0xE0042008;
        const uint FL = 0x40023C00, KEYR = FL + 4, SR = FL + 0x0C, CR = FL + 0x10, OPTCR = FL + 0x14;
        const uint SR_BSY = 1u << 16, SR_ERR = 0xF2, CR_LOCK = 1u << 31, PSIZE32 = 2u << 8;

        static readonly uint[] SectorStart = { 0x0000, 0x4000, 0x8000, 0xC000, 0x10000, 0x20000, 0x40000, 0x60000, 0x80000, 0xA0000, 0xC0000, 0xE0000, 0x100000 };

        static uint R(StLink st, uint a) { return st.Read32(a, 1)[0]; }

        static void Wait(StLink st, int ms, string what)
        {
            var until = DateTime.Now.AddMilliseconds(ms);
            for (; ; )
            {
                uint sr = R(st, SR);
                if ((sr & SR_ERR) != 0) throw new Exception(what + ": flash hatası (SR=0x" + sr.ToString("X") + ")");
                if ((sr & SR_BSY) == 0) return;
                if (DateTime.Now > until) throw new Exception(what + ": zaman aşımı");
                Thread.Sleep(2);
            }
        }

        static void ResetTry(StLink st)
        {
            try { st.Write32(AIRCR, 0x05FA0004); } catch { }
            Thread.Sleep(30);
        }

        // Nothing is erased yet: the firmware on the board must run again, not stay halted
        static Exception Refuse(StLink st, string why)
        {
            try { RunAfterReset(st); } catch { }
            return new Exception(why);
        }

        static uint Prepare(StLink st, Action<int, string> report, out uint opt)
        {
            report(0, "Kart tanınıyor...");
            uint id = R(st, DBG_IDCODE) & 0xFFF;
            if (id != 0x413) throw new Exception("Bu kart desteklenmiyor (aygıt kimliği 0x" + id.ToString("X3") + "; STM32F405/407 bekleniyor)");
            uint sizeKb = R(st, 0x1FFF7A20) >> 16;
            if (sizeKb == 0 || sizeKb > 1024) sizeKb = 1024;
            report(0, "İşlemci durduruluyor...");
            st.Write32(DHCSR, 0xA05F0003);
            st.Write32(DEMCR, 1);
            ResetTry(st);
            bool halted = false;
            for (int i = 0; i < 50 && !halted; i++)
            {
                try { halted = (R(st, DHCSR) & (1u << 17)) != 0; } catch { }
                if (!halted) Thread.Sleep(10);
            }
            if (!halted) throw Refuse(st, "İşlemci durdurulamadı");
            st.Write32(DBG_APB1FZ, R(st, DBG_APB1FZ) | (1u << 11) | (1u << 12));
            opt = R(st, OPTCR);
            if (((opt >> 8) & 0xFF) != 0xAA) throw Refuse(st, "Kartta okuma koruması (RDP) açık; önce STM32CubeProgrammer ile kaldırılmalı");
            return sizeKb;
        }

        static void Unlock(StLink st)
        {
            if ((R(st, CR) & CR_LOCK) != 0) { st.Write32(KEYR, 0x45670123); st.Write32(KEYR, 0xCDEF89AB); }
            if ((R(st, CR) & CR_LOCK) != 0) throw new Exception("Flash kilidi açılamadı");
        }

        static void RunAfterReset(StLink st)
        {
            st.Write32(DEMCR, 0);
            st.Write32(DHCSR, 0xA05F0001);
            ResetTry(st);
            try { st.Write32(DHCSR, 0xA05F0000); } catch { }
        }

        public static void Erase(StLink st, Action<int, string> report)
        {
            uint opt;
            uint sizeKb = Prepare(st, report, out opt);
            int n = sizeKb >= 1024 ? 12 : sizeKb >= 512 ? 8 : 6;
            for (int s = 0; s < n; s++)
                if ((opt & (1u << (16 + s))) == 0) throw Refuse(st, "Flash sektör " + s + " yazmaya karşı korumalı");
            Unlock(st);
            try
            {
                Wait(st, 2000, "Hazırlık");
                st.Write32(SR, 0xF3);
                report(5, "Bütün flash siliniyor (" + sizeKb + " kB, yaklaşık 10 saniye)...");
                st.Write32(CR, PSIZE32 | 4u);
                st.Write32(CR, PSIZE32 | 4u | (1u << 16));
                var t0 = DateTime.Now;
                for (; ; )
                {
                    uint sr = R(st, SR);
                    if ((sr & SR_ERR) != 0) throw new Exception("Silme: flash hatası (SR=0x" + sr.ToString("X") + ")");
                    if ((sr & SR_BSY) == 0) break;
                    double el = (DateTime.Now - t0).TotalMilliseconds;
                    if (el > 40000) throw new Exception("Silme: zaman aşımı");
                    report(5 + Math.Min(65, (int)(el / 200)), "Bütün flash siliniyor (" + sizeKb + " kB)...");
                    Thread.Sleep(100);
                }
            }
            finally
            {
                try { st.Write32(CR, 0); st.Write32(CR, CR_LOCK); } catch { }
            }
            int total = (int)sizeKb * 1024, v = 0;
            while (v < total)
            {
                int k = Math.Min(total - v, 4096);
                byte[] got = st.Read(FwImage.FlashBase + (uint)v, k);
                for (int i = 0; i < k; i++)
                    if (got[i] != 0xFF) throw new Exception("Silme doğrulanamadı: 0x" + (FwImage.FlashBase + (uint)(v + i)).ToString("X8") + " adresi boş değil");
                v += k;
                report(70 + 28 * v / total, "Boş olduğu doğrulanıyor...");
            }
            RunAfterReset(st);
            report(100, "Yazılım silindi: " + sizeKb + " kB flash boş, doğrulandı");
        }

        public static void Write(StLink st, FwImage img, Action<int, string> report)
        {
            uint opt;
            uint sizeKb = Prepare(st, report, out opt);
            uint end = img.Base + (uint)img.Data.Length;
            if (end > FwImage.FlashBase + sizeKb * 1024) throw Refuse(st, "Dosya bu kartın flash'ına sığmıyor (" + sizeKb + " kB)");

            int s0 = -1, s1 = -1;
            for (int s = 0; s < 12; s++)
            {
                uint a = FwImage.FlashBase + SectorStart[s], b = FwImage.FlashBase + SectorStart[s + 1];
                if (a < end && b > img.Base) { if (s0 < 0) s0 = s; s1 = s; }
            }
            for (int s = s0; s <= s1; s++)
                if ((opt & (1u << (16 + s))) == 0) throw Refuse(st, "Flash sektör " + s + " yazmaya karşı korumalı");

            Unlock(st);
            try
            {
                Wait(st, 2000, "Hazırlık");
                st.Write32(SR, 0xF3);
                for (int s = s0; s <= s1; s++)
                {
                    report(5 + 35 * (s - s0) / (s1 - s0 + 1), "Siliniyor: sektör " + s + " (" + (s1 - s0 + 1) + " sektör)");
                    st.Write32(CR, PSIZE32 | 2u | ((uint)s << 3));
                    st.Write32(CR, PSIZE32 | 2u | ((uint)s << 3) | (1u << 16));
                    Wait(st, 8000, "Sektör " + s + " silme");
                }
                st.Write32(CR, PSIZE32 | 1u);
                int total = img.Data.Length, done = 0;
                while (done < total)
                {
                    uint a = img.Base + (uint)done;
                    int n = Math.Min(total - done, 1024 - (int)(a & 1023));
                    bool blank = true;
                    for (int k = 0; k < n && blank; k++) blank = img.Data[done + k] == 0xFF;
                    if (!blank)
                    {
                        var w = new uint[n / 4];
                        for (int k = 0; k < w.Length; k++) w[k] = BitConverter.ToUInt32(img.Data, done + 4 * k);
                        st.Write32(a, w);
                        Wait(st, 1000, "Yazma 0x" + a.ToString("X8"));
                    }
                    done += n;
                    report(40 + 40 * done / total, "Yazılıyor: " + (done / 1024) + " / " + (total / 1024) + " kB");
                }
            }
            finally
            {
                try { st.Write32(CR, 0); st.Write32(CR, CR_LOCK); } catch { }
            }

            int vdone = 0;
            while (vdone < img.Data.Length)
            {
                int n = Math.Min(img.Data.Length - vdone, 4096);
                byte[] got = st.Read(img.Base + (uint)vdone, n);
                for (int k = 0; k < n; k++)
                    if (got[k] != img.Data[vdone + k])
                        throw new Exception("Doğrulama hatası: 0x" + (img.Base + (uint)(vdone + k)).ToString("X8") + " adresinde yazılan veri tutmuyor");
                vdone += n;
                report(80 + 18 * vdone / img.Data.Length, "Doğrulanıyor...");
            }

            report(99, "Kart yeniden başlatılıyor...");
            RunAfterReset(st);
            report(100, "Yükleme tamam: " + img.Kind + ", " + ((img.Data.Length + 1023) / 1024) + " kB, doğrulandı");
        }
    }

    class Board
    {
        const uint APP_MAGIC = 0x54454C4D, APP_VERSION = 2, CMD_MAGIC = 0xC0DE5EED, STOP_MAGIC = 0x5704C0DE, LINK_MAGIC = 0x43444C42;
        static readonly string[] Fields = { "magic", "version", "loops", "state", "fault", "fault_last", "rpm", "duty_permille", "current_ma",
            "vbus_mv", "temp_c10", "pot_permille", "src", "rpm_target", "cmd_value", "starts", "link_losses", "vbus_valid", "temp_cal_ok",
            "reset_cause", "boot", "wdg_ok", "clock_status", "gpio_locked", "crash_type", "crash_pc", "overruns", "poll_cyc_max", "adc_seq",
            "catches", "demag_steps", "advance_deg", "beep_toggles", "arm_flags", "limit_flags", "reversed", "start_rpm", "start_duty",
            "mcfg_status", "mcfg_pole_pairs", "mcfg_kv", "mcfg_duty_min", "mcfg_align_duty", "mcfg_ramp_duty", "mcfg_ramp_start_us", "mcfg_ramp_decay",
            "mcfg_adv_low", "mcfg_adv_high" };   // not in firmware before the advance setting

        public readonly object Lock = new object();
        public StLink St;
        public uint[] Dir;
        public byte[] UiGz;
        public string Error = "Bağlanılıyor";
        public bool Verified;
        public Dictionary<string, object> Last = new Dictionary<string, object>();
        public bool Enabled; public uint Src = 1, Value, Hb; bool written = true;
        public volatile bool Reverse;   // reverse request, only the gamepad sets it
        public bool? Stop;
        public uint[] GainsSet; public uint? WindSet, PotSet;
        public Dictionary<string, object> Gains, Sim;
        public DateTime PageSeen = DateTime.MinValue, PausedUntil = DateTime.MinValue;   // PageSeen: browser page only
        static readonly Stopwatch clock = Stopwatch.StartNew();   // command age must not follow the wall clock (it can be set back)
        long cmdSeen = -1000000, pageSeen = -1000000;   // ms on clock: last sign of life from whoever drives (page or gamepad) / from any page
        string cmdPage;   // id of the page that sent the last command, null for the gamepad: another open tab must not keep its speed alive
        readonly object cmdLock = new object();   // Enabled, Src, Value, Stop, cmdSeen, cmdPage: written by HTTP, gamepad and board threads
        readonly AutoResetEvent wake = new AutoResetEvent(false);   // a stop does not wait for the next poll
        public double CmdIdleMs { get { lock (cmdLock) return clock.ElapsedMilliseconds - cmdSeen; } }
        public double IdleMs { get { lock (cmdLock) return clock.ElapsedMilliseconds - Math.Max(cmdSeen, pageSeen); } }
        public event Action Attached;
        public volatile bool FlashBusy, FlashOk;
        public volatile int FlashPct, FlashGen;
        public volatile string FlashMsg = "", FlashKind = "";

        public void Run()
        {
            for (; ; )
            {
                try
                {
                    if (FlashBusy || DateTime.Now < PausedUntil) { Thread.Sleep(200); continue; }
                    if (St == null)
                    {
                        StLink s;
                        lock (Lock)
                        {
                            if (FlashBusy) continue;
                            s = StLink.Open();
                            St = s;
                        }
                        if (s == null)
                        {
                            Verified = false;
                            Error = Driver.DevicePresent() ? "ST-Link takılı ama sürücüsü kurulu değil" : "ST-Link takılı değil";
                            Thread.Sleep(800); continue;
                        }
                        lock (Lock) { if (St != s) continue; Attach(); }
                        if (Attached != null) Attached();
                    }
                    lock (Lock) { if (St == null) continue; Tick(); }
                    Error = "";
                }
                catch (Exception e)
                {
                    Error = e.Message; Verified = false;
                    Drop();
                    Thread.Sleep(500);
                }
                wake.WaitOne(50);
            }
        }

        public void Drop()
        {
            lock (Lock)
            {
                if (St != null) { try { St.Dispose(); } catch { } }
                St = null; Dir = null;
            }
        }

        void Attach()
        {
            uint[] w = St.Read32(0x08000000, 256);
            int i = -1;
            for (int k = 17; k < w.Length; k++) if (w[k] == LINK_MAGIC) { i = k; break; }
            if (i < 0) { UiGz = null; throw new Exception("Kartta arayüzü taşıyan yazılım yok (önce güncel yazılım yüklenmeli)"); }
            uint[] f = St.Read32(0x08000000 + 4u * (uint)i, 13);
            byte[] gz = f[12] > 0 ? St.Read(f[11], (int)((f[12] + 3) & ~3u)) : null;
            if (gz != null) Array.Resize(ref gz, (int)f[12]);
            UiGz = gz; Dir = f;
            lock (cmdLock) if (Stop != true) Stop = null;   // an emergency stop pressed while the board was away must survive the reconnect
        }

        void Tick()
        {
            uint app = Dir[2], cmd = Dir[4];
            bool hasStop = Dir[5] >= 20;
            uint[] v = St.Read32(app, Math.Min((int)Dir[3] / 4, Fields.Length));
            var s = new Dictionary<string, object>();
            for (int k = 0; k < v.Length; k++) s[Fields[k]] = (long)v[k];
            if (v.Length > 10) s["temp_c10"] = (long)(int)v[10];
            Verified = v[0] == APP_MAGIC && v[1] == APP_VERSION;
            if (!Verified) throw new Exception("Kartta beklenen yazılım yok; yazma kapalı");
            if (hasStop)
            {
                uint word = St.Read32(cmd + 16, 1)[0];
                uint want;
                lock (cmdLock) { if (Stop == null) Stop = word == STOP_MAGIC; want = Stop.Value ? STOP_MAGIC : 0; }
                if (word != want) St.Write32(cmd + 16, want);
            }
            else lock (cmdLock) if (Stop == null) Stop = false;
            bool alive; uint src, val;
            alive = CmdAlive(out src, out val);
            if (Dir[5] >= 24)
            {
                uint d = alive && Reverse ? 1u : 0u;
                St.Write32(cmd + 20, d);   // every tick: a board reset clears it without us noticing
            }
            if (alive) { Hb++; St.Write32(cmd, CMD_MAGIC, src, val, Hb); }
            else if (written) St.Write32(cmd, 0, 0, 0, Hb);
            written = alive;
            if (Dir[9] != 0)
            {
                var gs = GainsSet;   // clear only what was written: a newer value may arrive meanwhile
                if (gs != null) { St.Write32(Dir[9], gs); if (GainsSet == gs) GainsSet = null; }
                uint[] g = St.Read32(Dir[9], 2);
                Gains = new Dictionary<string, object> { { "kp", (long)g[0] }, { "ki", (long)g[1] } };
            }
            if (Dir[10] != 0)
            {
                uint? ws = WindSet, ps = PotSet;
                if (ws != null) { St.Write32(Dir[10] + 20, ws.Value); if (WindSet == ws) WindSet = null; }
                if (ps != null) { St.Write32(Dir[10] + 28, ps.Value); if (PotSet == ps) PotSet = null; }
                uint[] w = St.Read32(Dir[10] + 20, 3);
                Sim = new Dictionary<string, object> { { "wind", (long)w[0] }, { "wind_now", (long)w[1] }, { "pot", w[2] >= 1 && w[2] <= 1001 ? (long)w[2] - 1 : -1L } };
            }
            Last = s;
            Recorder.Feed(s);
            var fix = Medic.Feed(s, Value == 0 && !Tuner.Busy && !FlashBusy, clock.ElapsedMilliseconds);
            if (fix != null) ThreadPool.QueueUserWorkItem(o => Medic.Saved(StartMotor(fix)));   // not here: saving drops the link this thread is using
        }

        // A command whose sender went silent is dropped, not paused: it must not come back when the sender wakes up.
        bool CmdAlive(out uint src, out uint val)
        {
            lock (cmdLock)
            {
                if (Stop == true || clock.ElapsedMilliseconds - cmdSeen >= 500) { Enabled = false; Value = 0; }
                src = Src; val = Value;
                return Enabled;
            }
        }

        public Dictionary<string, object> Status(string page = null)
        {
            PageSeen = DateTime.Now;
            lock (cmdLock)
            {
                pageSeen = clock.ElapsedMilliseconds;
                if (page != null && page == cmdPage) cmdSeen = pageSeen;
            }
            var d = new Dictionary<string, object>(Last);
            d["error"] = Error;
            d["control"] = new Dictionary<string, object> { { "enabled", Enabled }, { "src", (long)Src }, { "value", (long)Value } };
            d["stop"] = Stop == true;
            d["sim"] = Sim; d["gains"] = Gains;
            d["flash"] = new Dictionary<string, object> { { "busy", FlashBusy }, { "ok", FlashOk }, { "pct", (long)FlashPct }, { "msg", FlashMsg }, { "gen", (long)FlashGen } };
            return d;
        }

        public string StartFlash(byte[] file, string name)
        {
            if (Tuner.Busy) return "Otomatik ayar sürüyor";
            FwImage img;
            try { img = FwImage.Parse(file, name); }
            catch (Exception e) { return e.Message; }
            return StartJob("Yazılım yükleniyor: " + Path.GetFileName(name ?? "") + " (" + img.Kind + ", " + ((img.Data.Length + 1023) / 1024) + " kB)",
                "Yazılım Yükleniyor", (st, rep) => Flasher.Write(st, img, rep));
        }

        public string StartErase()
        {
            if (Tuner.Busy) return "Otomatik ayar sürüyor";
            return StartJob("Karttaki yazılım siliniyor", "Yazılım Siliniyor", Flasher.Erase);
        }

        // Motor settings (Motor/motor_cfg.h). The board reads them at boot and checks them again.
        const uint MCFG_ADDR = 0x080E0000, MCFG_MAGIC = 0x32434647, MCFG_MAGIC_V1 = 0x4D434647;   // V1: without the advance

        public string StartMotor(int[] v)   // null: back to the defaults
        {
            object st, rpm;
            var l = Last;
            if (!Verified || !l.TryGetValue("state", out st) || !l.TryGetValue("rpm", out rpm)) return "Kart bağlı değil";
            if (!l.ContainsKey("mcfg_status")) return "Karttaki yazılım motor ayarlarını desteklemiyor; önce güncel yazılımı yükleyin";
            if ((long)rpm != 0 || ((long)st > 1 && (long)st != 5)) return "Motor dönerken ayar değiştirilemez; önce motoru durdurun";
            int n = l.ContainsKey("mcfg_adv_low") ? 9 : 7;
            var d = new byte[8 + 4 * n];
            for (int i = 0; i < d.Length; i++) d[i] = 0xFF;
            if (v != null)
            {
                if (v.Length < n) { int had = v.Length; var w = Tuner.CfgOf(l); Array.Copy(v, w, had); v = w; }   // a motor saved before the advance setting
                string e = MotorError(v);
                if (e != null) return e;
                BitConverter.GetBytes(n == 9 ? MCFG_MAGIC : MCFG_MAGIC_V1).CopyTo(d, 0);
                for (int i = 0; i < n; i++) BitConverter.GetBytes(v[i]).CopyTo(d, 4 + 4 * i);
                BitConverter.GetBytes(Crc32(d, 4, 4 * n)).CopyTo(d, 4 + 4 * n);
            }
            var img = new FwImage { Base = MCFG_ADDR, Data = d, Kind = "motor ayarları" };
            return StartJob("Motor ayarları yazılıyor" + (v == null ? " (varsayılan)" : ": " + string.Join(", ", v)), "Motor Ayarları Yazılıyor", (s, rep) => Flasher.Write(s, img, rep));
        }

        // Same limits as mcfg_valid() in the firmware (7000: tuned KV x pole pairs, 1000 us: RAMP_STEP_END_US, 36: RAMP_HOLD_STEPS)
        static string MotorError(int[] v)
        {
            string[] name = { "Kutup çifti", "KV", "En düşük duty (‰)", "Hizalama duty (‰)", "Kalkış duty (‰)", "İlk adım (µs)", "Adım kısalması (‰)", "Düşük hız avansı (°)", "Yüksek hız avansı (°)" };
            int[] lo = { 1, 100, v.Length > 8 ? 60 : 70, 30, 130, 5000, 980, 0, 5 }, hi = { 20, 5000, 250, 200, 300, 20000, 998, 25, 25 };
            for (int i = 0; i < v.Length; i++) if (v[i] < lo[i] || v[i] > hi[i]) return name[i] + " " + lo[i] + " ile " + hi[i] + " arasında olmalı";
            if (v[3] > v[4]) return "Hizalama duty, kalkış duty değerinden büyük olamaz";
            if (v.Length > 8 && v[7] > v[8]) return "Düşük hız avansı, yüksek hız avansından büyük olamaz";
            int end = Math.Max(200, Math.Min(2000, 1000 * 7000 / (v[0] * v[1])));
            if ((v[5] - end) * 1000 / (1000 - v[6]) + 36 * end > 2700000) return "Kalkış 2,7 saniyeyi geçiyor: ilk adımı ya da adım kısalmasını küçültün";
            return null;
        }

        static uint Crc32(byte[] b, int at, int n)
        {
            uint c = 0xFFFFFFFF;
            for (int i = at; i < at + n; i++) { c ^= b[i]; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1; }
            return ~c;
        }

        string StartJob(string logLine, string busyText, Action<StLink, Action<int, string>> job)
        {
            lock (Lock)
            {
                if (FlashBusy) return "Zaten bir yükleme ya da silme işlemi sürüyor";
                if (Program.DriverBusy) return "Sürücü işlemi sürüyor; bitince yeniden deneyin";
                FlashBusy = true;
                Enabled = false; Value = 0;
                if (St != null && Dir != null) { try { St.Write32(Dir[4], 0, 0, 0, Hb); } catch { } }
                Drop();
            }
            FlashOk = false; FlashPct = 0; FlashMsg = "Başlıyor..."; FlashKind = busyText; FlashGen++;
            Program.Log(logLine);
            new Thread(() =>
            {
                StLink st = null;
                try
                {
                    Verified = false; Error = busyText;
                    for (int i = 0; i < 10 && st == null; i++)
                    {
                        try { st = StLink.Open(); } catch { if (i == 9) throw; }
                        if (st == null) Thread.Sleep(200);
                    }
                    if (st == null) throw new Exception("ST-Link bulunamadı");
                    job(st, (p, m) => { FlashPct = p; FlashMsg = m; });
                    UiGz = null; FlashOk = true;
                }
                catch (Exception e) { FlashMsg = "İşlem başarısız: " + e.Message; }
                finally
                {
                    if (st != null) st.Dispose();
                    Program.Log(FlashMsg);
                    FlashBusy = false;
                }
            }) { IsBackground = true }.Start();
            return null;
        }

        public void SetCmd(bool en, int src, int value, string page = null)
        {
            if (src != 1 && src != 2) src = 1;
            value = Math.Max(0, Math.Min(src == 1 ? 850 : 30000, value));
            lock (cmdLock)
            {
                if (Stop == true) en = false;
                if (!en || !Enabled) value = 0;
                if (value == 0 && Value != 0) wake.Set();
                Enabled = en; Src = (uint)src; Value = (uint)value;
                cmdSeen = clock.ElapsedMilliseconds; cmdPage = page;
            }
        }

        public void SetStop(bool on)
        {
            lock (cmdLock) { Stop = on; if (on) { Enabled = false; Value = 0; } }
            wake.Set();
        }

        public void Release(double sec)
        {
            PausedUntil = DateTime.Now.AddSeconds(Math.Max(0, Math.Min(120, sec)));
            Drop();
            Verified = false;
            Error = "ST-Link başka bir araca bırakıldı";
        }

        public object Scope(int decim, int trig, int n)
        {
            if (Tuner.Busy) return new Dictionary<string, object> { { "error", "otomatik ayar sürüyor" } };
            decim = Math.Max(1, Math.Min(1000, decim)); trig = trig != 0 ? 1 : 0;
            StLink st; uint[] dir;
            lock (Lock) { st = St; dir = Dir; }
            if (!Verified || st == null || dir == null) return new Dictionary<string, object> { { "error", "kart bağlı değil" } };
            uint a = dir[6], buf = dir[7];
            n = Math.Max(16, Math.Min((int)dir[8], n));
            uint seq0 = st.Read32(a + 32, 1)[0];
            st.Write32(a + 16, (uint)decim, (uint)trig);
            st.Write32(a + 24, 0);
            st.Write32(a + 12, 1);
            var until = DateTime.Now.AddSeconds(Math.Max(1.0, dir[8] * decim / 30000.0 * 1.5 + 0.5));
            while (st.Read32(a + 32, 1)[0] == seq0)
            {
                Thread.Sleep(5);
                if (DateTime.Now > until) { st.Write32(a + 12, 0); return new Dictionary<string, object> { { "error", "tetik gelmedi" } }; }
            }
            uint[] w = st.Read32(buf, n * 4);
            var smp = new List<object>(n);
            for (int i = 0; i < n; i++)
            {
                uint q0 = w[4 * i], q1 = w[4 * i + 1], q2 = w[4 * i + 2], q3 = w[4 * i + 3];
                smp.Add(new Dictionary<string, object> {
                    { "b", new long[] { q0 & 0xFFFF, q0 >> 16, q1 & 0xFFFF } }, { "n", (long)(q1 >> 16) },
                    { "s", new long[] { q2 & 0xFFFF, q2 >> 16, q3 & 0xFFFF } },
                    { "ccr", (long)((q3 >> 16) & 0xFFF) }, { "step", (long)((q3 >> 28) & 7) } });
            }
            return new Dictionary<string, object> { { "rate", 30000.0 / decim }, { "samples", smp } };
        }

        // Non-blocking halves of Scope(), for a capture that runs while the motor is being driven
        public void ScopeArm(int decim, int trig)
        {
            StLink st; uint[] dir;
            lock (Lock) { st = St; dir = Dir; }
            if (st == null || dir == null) return;
            try
            {
                st.Write32(dir[6] + 12, 0); Thread.Sleep(1);   // one PWM turn with arm = 0 restarts the sample index
                st.Write32(dir[6] + 16, (uint)decim, (uint)trig, 0, 0);
                st.Write32(dir[6] + 12, 1);
            }
            catch { }   // the poll thread reports a lost link
        }

        public uint[] ScopeTake(bool partial)   // 4 words a sample; null: not finished (or link lost)
        {
            StLink st; uint[] dir;
            lock (Lock) { st = St; dir = Dir; }
            if (st == null || dir == null) return null;
            try
            {
                uint[] c = st.Read32(dir[6] + 24, 2);   // done, count
                if (c[0] == 0 && !partial) return null;
                if (c[0] == 0) st.Write32(dir[6] + 12, 0);
                int n = (int)Math.Min(c[1], dir[8]);
                return n == 0 ? null : st.Read32(dir[7], n * 4);
            }
            catch { return null; }
        }

        public void Shutdown()
        {
            lock (Lock)
            {
                if (St != null && Dir != null)
                {
                    try { St.Write32(Dir[4], 0, 0, 0, Hb); } catch { }
                }
            }
            Drop();
        }
    }

    // What the automatic motor setting needs from the board: the real one below, a simulated motor in Tools/dev/TuneTest.cs.
    interface IRig
    {
        Dictionary<string, object> S { get; }   // latest telemetry, null while the board is away
        string Ended { get; }                    // why the session must stop now (stop button, page closed), null if it may go on
        void Drive(int duty, bool rev);          // must be repeated: a command older than 500 ms is dropped
        string Save(int[] cfg);                  // null cfg: defaults; returns an error or null once the board runs with it
        void ScopeArm(int decim);
        uint[] ScopeTake(bool partial);          // 4 words a sample; null if the capture is not finished
        void Wait(int ms);
        long Now { get; }
    }

    class BoardRig : IRig
    {
        readonly Board b;
        static readonly Stopwatch clock = Stopwatch.StartNew();
        public volatile bool Cancel;
        public BoardRig(Board board) { b = board; }
        public Dictionary<string, object> S { get { return b.St != null && b.Verified && !b.FlashBusy ? b.Last : null; } }
        public string Ended
        {
            get
            {
                if (b.Stop == true) return "Acil dur basıldı.";
                if (Cancel) return "Siz durdurdunuz.";
                if (Math.Abs((DateTime.Now - b.PageSeen).TotalSeconds) > 5) return "Sayfa kapandı ya da arka planda kaldı; ayar sırasında sayfa ekranda açık kalmalı.";
                return null;
            }
        }
        public void Drive(int duty, bool rev) { if (Ended != null) duty = 0; b.Reverse = rev; b.SetCmd(true, 1, duty); }
        public void Finish() { b.SetCmd(false, 1, 0); b.Reverse = false; }   // the last try may have been a reverse one: the page only drives forward
        public string Save(int[] cfg)
        {
            string e = b.StartMotor(cfg);
            if (e != null) return e;
            long t = Now;
            while (b.FlashBusy) { Wait(50); if (Now - t > 60000) return "Ayar yazma zaman aşımı"; }
            if (!b.FlashOk) return b.FlashMsg;
            for (t = Now; Now - t < 15000; Wait(50))
            {
                var s = S; object st;
                if (s != null && s.TryGetValue("mcfg_status", out st) && (cfg == null ? (long)st == 0 : (long)st == 1 && Tuner.Same(Tuner.CfgOf(s), cfg))) return null;
            }
            return "Kart yeni ayarla açılmadı";
        }
        public void ScopeArm(int decim) { b.ScopeArm(decim, 0); }
        public uint[] ScopeTake(bool partial) { return b.ScopeTake(partial); }
        public void Wait(int ms) { Thread.Sleep(ms); }
        public long Now { get { return clock.ElapsedMilliseconds; } }
    }

    // One-button motor setting: tries start settings from low power upwards on the real motor, then the speed and current over the whole
    // power range, the lowest steady speed and acceleration, in both directions. One setting serves both directions, with and without a propeller.
    class Tuner
    {
        const int PP = 0, KV = 1, MIN = 2, ALIGN = 3, RAMP = 4, START = 5, DECAY = 6, ADVLO = 7, ADVHI = 8;
        const int TOP = 600;                 // acceleration test, permille
        const double PEAK_MAX = 11.0;        // A, expected ramp peak of a stronger step: the board trips at 12 A
        const int STARTS_MAX = 70, FAILS_MAX = 6, TIME_MAX = 15 * 60000, REST_MS = 3000, REST_FAIL_MS = 5000, HOT = 700, COOL = 550;
        static readonly string[] Keys = { "mcfg_pole_pairs", "mcfg_kv", "mcfg_duty_min", "mcfg_align_duty", "mcfg_ramp_duty", "mcfg_ramp_start_us", "mcfg_ramp_decay", "mcfg_adv_low", "mcfg_adv_high" };
        // align, ramp, first step, decay
        static readonly int[][] Power = { new[] { 70, 130, 10000, 995 }, new[] { 80, 145, 10000, 995 }, new[] { 95, 165, 10000, 995 }, new[] { 115, 190, 10000, 995 }, new[] { 135, 220, 10000, 995 } };
        static readonly int[][] Gentle = { new[] { 50, 130, 15000, 993 }, new[] { 40, 130, 20000, 992 } };   // less current is only possible with a slower ramp
        static readonly int[] MinDuty = { 120, 100, 80, 70, 60 };   // 60: the lowest the board accepts, 70 before the advance setting
        static readonly int[] Sweep = { 150, 200, 300, 400, 500, 600, 700, 800, 850 };   // 850: the board's own limit
        const int ADV_SLOW = 300;            // permille: slow enough that only the low advance counts
        const int SAG_MV = 700; const double SUPPLY_USE = 0.8;
        const int SWEEP_MA = 8000, NEXT_MA = 10000, ERPM_MAX = 110000;   // the board limits at 10 A and cannot commutate above 125 000 electrical rpm

        class Halt : Exception { public Halt(string m) : base(m) { } }
        class Glitch : Exception { }         // the link dropped for a moment: the shot does not count

        public class Shot
        {
            public string Kind = "", Where = ""; public bool Rev; public int[] Cfg; public bool Ok; public int Fault; public string Why = "";
            public double Peak; public double? Leak; public int StartMs, RpmMin, RpmTop, VbusMv; public Point Low; public double Worth;   // Worth: see BestAdvance
            public readonly List<uint[]> Caps = new List<uint[]>();
        }

        public class Point { public bool Rev; public int Duty, Rpm, Ma, Mv; }

        readonly bool prop, both; readonly int[] other;    // other: the setting found for the same motor with / without the propeller
        readonly List<Point> map = new List<Point>();
        readonly double supply;                            // A the power supply can give, 0 = not known
        bool rev; int top = TOP; string limit;             // limit: why the sweep ended below full power
        public Tuner(IRig r, Action<string> saveJson, bool withProp = false, bool bothWays = true, int[] otherCfg = null, double supplyA = 0) { supply = supplyA; rig = r; save = saveJson; prop = withProp; both = bothWays; other = otherCfg; }
        readonly IRig rig; readonly Action<string> save;   // save: JSON of the whole session
        readonly object sync = new object();
        readonly List<string> log = new List<string>();
        readonly List<Shot> shots = new List<Shot>();
        string step = "Hazırlanıyor", state = "run", title = "";
        int pct, starts, failsInRow, glitches; long t0;
        int[] old, cur; bool oldStored; double? leak;   // leak: see Leak(), for the scope page

        public bool Done { get { return state != "run"; } }
        public static int[] CfgOf(Dictionary<string, object> s) { var c = new List<int>(); foreach (var k in Keys) if (s.ContainsKey(k)) c.Add((int)(long)s[k]); return c.ToArray(); }
        public static bool Same(int[] a, int[] c) { for (int i = 0; i < Math.Min(a.Length, c.Length); i++) if (a[i] != c[i]) return false; return true; }

        public Dictionary<string, object> View()
        {
            lock (sync) return new Dictionary<string, object> { { "state", state }, { "title", title }, { "step", step }, { "pct", pct }, { "starts", starts },
                { "log", log.ToArray() }, { "old", old }, { "now", cur }, { "leak", leak }, { "prop", prop }, { "map", map.ToArray() } };
        }

        void Say(string m) { lock (sync) log.Add(m); }
        void Step(int p, string m) { lock (sync) { pct = Math.Max(pct, p); step = m; } }
        void End(string st, string t) { lock (sync) { title = t; step = ""; pct = 100; state = st; } }

        static string P(int permille) { return "%" + (permille / 10.0).ToString("0.#", Tr); }
        static readonly System.Globalization.CultureInfo Tr = new System.Globalization.CultureInfo("tr-TR");

        static string FaultText(int f)
        {
            switch (f)
            {
                case 1: case 2: return "aşırı akım";
                case 3: return "besleme gerilimi düştü";
                case 4: return "besleme gerilimi yükseldi";
                case 5: return "motor başlamadan önce dönüyordu";
                case 6: return "hizalamada aşırı akım";
                case 7: return "motor kalkamadı";
                case 8: return "motor senkronu kaybetti";
                case 11: return "kart çok ısındı";
                case 14: return "acil dur";
                default: return "kart hatası " + f;
            }
        }
        static bool Over(int f) { return f == 1 || f == 2 || f == 6; }
        static bool Weak(int f) { return f == 7 || f == 8; }

        static long L(Dictionary<string, object> s, string k) { object v; return s.TryGetValue(k, out v) ? Convert.ToInt64(v) : 0; }

        // Every wait goes through here: the stop button, the temperature and the time limit work at any moment.
        Dictionary<string, object> Tick(int ms, int duty)
        {
            string e = rig.Ended;
            if (e != null) throw new Halt(e);
            if (rig.Now - t0 > TIME_MAX) throw new Halt("Süre sınırı doldu.");
            rig.Drive(duty, rev);
            rig.Wait(ms);
            var s = rig.S;
            if (s != null && L(s, "temp_c10") > HOT) throw new Halt("Kart " + (HOT / 10) + " °C'yi geçti.");
            return s;
        }

        void Rest(int ms)
        {
            long t = rig.Now, ready = -1, limit = 20000;
            for (; ; )
            {
                var s = Tick(20, 0);
                bool ok = s != null && L(s, "state") == 1 && L(s, "fault") == 0 && L(s, "rpm") == 0 && (L(s, "arm_flags") & 7) == 7;
                if (!ok) ready = -1; else if (ready < 0) ready = rig.Now;
                if (ok && L(s, "temp_c10") > COOL) { limit = 5 * 60000; Step(0, "Kartın soğuması bekleniyor"); continue; }
                if (ok && rig.Now - ready >= ms) return;
                if (rig.Now - t > limit)
                {
                    if (s == null) throw new Halt("Kart bağlantısı geri gelmedi.");
                    if ((L(s, "arm_flags") & 3) != 3) throw new Halt("Karttaki potansiyometre sıfırda değil.");
                    throw new Halt(L(s, "fault") != 0 ? "Hata silinmiyor: " + FaultText((int)L(s, "fault")) + "." : "Kart hazır duruma gelmedi.");
                }
            }
        }

        void Use(int[] c)
        {
            if (cur != null && Same(cur, c)) return;
            Rest(REST_MS);   // saving stops the processor: never on a turning rotor
            string e = Save(c);
            if (e != null) throw new Halt("Ayar kaydedilemedi: " + e);
            Rest(1000);
        }

        string Save(int[] c)
        {
            string e = null;
            for (int i = 0; i < 3; i++)   // a loose SWD wire fails about one connection in twelve
            {
                if ((e = rig.Save(c)) == null) { var s = rig.S; lock (sync) cur = c ?? (s != null ? CfgOf(s) : old); return null; }
                rig.Wait(1500);
            }
            return e;
        }

        // low: hold the lowest duty, top: accelerate twice (slow and as fast as the board allows)
        Shot Try(int[] c, string kind, bool back)
        {
            for (; ; )
            {
                Rest(failsInRow > 0 ? REST_FAIL_MS : REST_MS);
                rev = back;      // only now: the rotor stands
                if (starts >= STARTS_MAX) throw new Halt("Deneme sayısı sınırı doldu.");
                lock (sync) starts++;
                var h = new Shot { Kind = kind, Rev = rev, Cfg = (int[])c.Clone() };
                bool counts = true;
                try { counts = Run(h); }
                catch (Glitch) { counts = false; if (++glitches > 6) throw new Halt("Kart bağlantısı sık kopuyor; SWD kablosunu kontrol edin."); }
                finally { rig.Drive(0, rev); }
                if (!counts) { if (h.Fault == 5 && ++glitches > 6) throw new Halt("Motor denemeler arasında durmuyor; dışarıdan döndüren bir şey olmamalı."); continue; }
                shots.Add(h);
                if (h.Ok) { failsInRow = 0; return h; }
                Say("Deneme " + starts + (rev ? " (ters yön)" : "") + ": " + h.Why + (h.Where != "" ? " (" + h.Where + ")" : "") + (h.Peak > 0 ? ", kalkış akımı en çok " + h.Peak.ToString("0.0", Tr) + " A" : "") + ".");
                if (!Over(h.Fault) && !Weak(h.Fault) && !((kind == "low" || kind == "map" || kind == "adv") && h.Fault <= 4)) throw new Halt("Ayarla düzelmeyecek bir hata: " + FaultText(h.Fault) + ".");
                if (++failsInRow >= FAILS_MAX) throw new Halt("Art arda " + FAILS_MAX + " deneme başarısız oldu.");
                return h;
            }
        }

        Dictionary<string, object> Alive(int duty)
        {
            var s = Tick(20, duty);
            if (s == null) throw new Glitch();
            return s;
        }

        bool Run(Shot h)
        {
            int min = h.Cfg[MIN]; string kind = h.Kind;
            var s = Alive(0);
            long catches = L(s, "catches");
            rig.ScopeArm(88);                 // 1024 samples = 3 s: the whole start
            long t = rig.Now; bool begun = false;
            for (; ; )
            {
                s = Alive(min);
                long st = L(s, "state"), el = rig.Now - t;
                if (L(s, "fault") != 0) { h.Fault = (int)L(s, "fault"); break; }
                if (st == 4) break;
                if (st == 2 || st == 3) begun = true;
                else if (begun || el > 1500) throw new Glitch();   // the board dropped the command
                if (el > 3800) { h.Fault = 7; break; }             // first ramp over: do not wait for the board's own retries
            }
            h.StartMs = (int)(rig.Now - t);
            uint[] cap = rig.ScopeTake(true);
            rig.Drive(h.Fault != 0 ? 0 : min, rev);
            if (cap == null || cap.Length < 400) throw new Glitch();
            h.Peak = PeakA(cap, (int)(h.StartMs * 30.0 / 88)); h.Caps.Add(cap);
            if (h.Fault == 5 || L(s, "catches") != catches) return false;   // the rotor was still turning: not a start from standstill
            if (h.Fault != 0) { h.Why = FaultText(h.Fault); h.Where = "kalkışta"; return true; }

            if (kind == "start") Hold(h, min, min, 0, 1200, "kalkıştan hemen sonra");
            else if (kind == "map") SweepUp(h, min);
            else if (kind == "low")
            {
                Hold(h, min, min, 0, 3000, "en düşük hızda");
                if (h.Fault == 0) Steady(h, min);
                if (h.Fault == 0) h.Low = Here();
                if (h.Fault == 0) Hold(h, min, Math.Min(300, top), 500, 700, "yavaştan hızlanırken");
                if (h.Fault == 0) Hold(h, min, min, 0, 2500, "yavaşlarken");
                if (h.Fault == 0) Steady(h, min);
            }
            else if (kind == "adv")
            {
                Hold(h, min, advDuty - 60, 1000, 800, "avans denenirken");
                // the step rate locks onto the PWM rate at some speeds and shifts the current there: measure across a range, not at one speed
                if (h.Fault == 0) Hold(h, advDuty - 60, advDuty, 2500, 0, "avans denenirken", 2500);
                if (h.Fault == 0 && powSum > 0) h.Worth = cubeSum / powSum;
            }
            else
            {
                Hold(h, min, min, 0, 800, "en düşük hızda");
                if (h.Fault == 0) Hold(h, min, top, 1500, 1000, "yavaş hızlanırken");
                if (h.Fault == 0) { h.RpmTop = rpmAvg; h.VbusMv = vbus; }
                if (h.Fault == 0) Hold(h, min, min, 0, 1500, "yavaşlarken");
                if (h.Fault == 0) Hold(h, min, top, 0, 800, "birden hızlanırken");
            }
            h.Ok = h.Fault == 0;
            return true;
        }

        Point Here() { return new Point { Rev = rev, Duty = dutyEnd, Rpm = rpmAvg, Ma = maAvg, Mv = vbus }; }

        // Raises the power step by step, ends early where the next step would pass the current or the speed the board can handle.
        void SweepUp(Shot h, int min)
        {
            uint[] slowCap = null; int from = min, idleMv = 0; limit = null;
            for (int i = 0; i < Sweep.Length; i++)
            {
                Hold(h, from, Sweep[i], 300, 1300, "güç yükseltilirken");
                if (h.Fault != 0) return;
                from = Sweep[i];
                lock (sync) map.Add(Here());
                h.RpmTop = rpmAvg; h.VbusMv = vbus;
                uint[] cap = h.Caps[h.Caps.Count - 1];
                if (i == 0) slowCap = cap; else if (from <= 600 && !rev) h.Leak = Leak(slowCap, cap) ?? h.Leak;
                if (i == 0) idleMv = vbus;
                if (i + 1 == Sweep.Length) return;
                double k = Sweep[i + 1] / (double)from;
                if (maAvg > SWEEP_MA || prop && maAvg * k * k > NEXT_MA) limit = "akım " + (maAvg / 1000.0).ToString("0.0", Tr) + " A oldu";
                else if (prop && supply > 0 && maAvg * from / 1e6 * k * k * k > SUPPLY_USE * supply) limit = "sonraki adım güç kaynağının " + supply.ToString("0.#", Tr) + " A sınırına yaklaşırdı";   // the supply sees duty * phase current
                else if (idleMv - vbus > SAG_MV) limit = "besleme gerilimi " + (vbus / 1000.0).ToString("0.0", Tr) + " V'a düştü";
                else if (rpmAvg * k * h.Cfg[PP] > ERPM_MAX) limit = "devir kartın sınırına yaklaştı";
                else if (dutyEnd < from - 5) limit = "kart gücü kendisi sınırladı";
                if (limit != null) { limit = P(from) + " güçte duruldu: " + limit + "."; return; }
            }
        }

        int rpmAvg, rpmLo, rpmHi, maAvg, dutyEnd, vbus; double cubeSum, powSum;   // over the last second of the latest Hold

        void Hold(Shot h, int from, int to, int rampMs, int holdMs, string where, int avgMs = 1000)
        {
            long t = rig.Now, sum = 0, ma = 0; int n = 0; cubeSum = powSum = 0; rpmLo = int.MaxValue; rpmHi = 0;
            rig.ScopeArm(1);
            for (; ; )
            {
                long el = rig.Now - t;
                if (el >= rampMs + holdMs) break;
                int duty = el < rampMs ? from + (int)((to - from) * el / rampMs) : to;
                var s = Alive(duty);
                uint[] cap = rig.ScopeTake(false);   // full-rate 34 ms windows back to back: shows the wave, and with luck the trip itself
                bool fault = L(s, "fault") != 0;
                if (cap != null) { if (h.Caps.Count > 2) h.Caps.RemoveAt(1); h.Caps.Add(cap); if (!fault) rig.ScopeArm(1); }
                if (fault)
                {
                    h.Fault = (int)L(s, "fault"); h.Why = FaultText(h.Fault); h.Where = where + ", " + P(duty);
                    rig.Drive(0, rev);
                    if (cap == null) { rig.Wait(40); cap = rig.ScopeTake(true); if (cap != null) h.Caps.Add(cap); }
                    return;
                }
                if (L(s, "state") != 4) throw new Glitch();
                if (el >= rampMs + holdMs - avgMs)
                {
                    int r = (int)L(s, "rpm"); sum += r; ma += L(s, "current_ma"); n++; rpmLo = Math.Min(rpmLo, r); rpmHi = Math.Max(rpmHi, r);
                    dutyEnd = (int)L(s, "duty_permille"); vbus = (int)L(s, "vbus_mv");
                    cubeSum += Math.Pow(r, 3); powSum += (double)dutyEnd * vbus * L(s, "current_ma");
                }
            }
            rpmAvg = n > 0 ? (int)(sum / n) : 0; maAvg = n > 0 ? (int)(ma / n) : 0;
        }

        void Steady(Shot h, int min)
        {
            h.RpmMin = rpmAvg;
            if (dutyEnd <= min + 5 && rpmHi - rpmLo <= rpmAvg * 3 / 10) return;
            h.Fault = 8; h.Why = dutyEnd > min + 5 ? "motor bu kadar yavaşlayamadı" : "hız dalgalanıyor"; h.Where = P(min);
        }

        public static double PeakA(uint[] cap, int n)   // highest current while a step is driven, first n samples
        {
            uint m = 0;
            for (int i = 0; i < cap.Length / 4 && i < n; i++)
            {
                if (((cap[4 * i + 3] >> 28) & 7) > 5) continue;
                m = Math.Max(m, Math.Max(cap[4 * i + 2] & 0xFFFF, Math.Max(cap[4 * i + 2] >> 16, cap[4 * i + 3] & 0xFFFF)));
            }
            return m * 0.00403;
        }

        // The floating phase in the on pulse = back-EMF + a share of the bus voltage from the uneven phase inductances. Both grow linearly with
        // the angle from the zero crossing: slope(per degree, of the bus) = B * rpm/Vbus + leak. Two speeds separate them; leak is returned.
        static readonly int[][] Phases = { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 2, 0 }, new[] { 1, 0, 2 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } };   // pwm, low, floating

        static bool Slope(uint[] w, out double slope, out double speed)   // speed: steps per sample and per ADC count of the bus
        {
            int n = w.Length / 4; slope = speed = 0;
            Func<int, int> step = i => (int)((w[4 * i + 3] >> 28) & 7);
            Func<int, int, double> v = (i, ph) => ph == 0 ? w[4 * i] & 0xFFFF : ph == 1 ? w[4 * i] >> 16 : w[4 * i + 1] & 0xFFFF;
            var edge = new List<int>();
            for (int i = 0; i < n; i++) { if (step(i) > 5) return false; if (i > 0 && step(i) != step(i - 1)) edge.Add(i); }
            if (edge.Count < 13) return false;
            double T = (edge[edge.Count - 1] - edge[0]) / (double)(edge.Count - 1), xy = 0, xx = 0, bus = 0; int m = 0;
            for (int e = 0; e + 1 < edge.Count; e++)
            {
                var ph = Phases[step(edge[e])];
                var x = new List<double>(); var y = new List<double>();
                for (int i = edge[e]; i < edge[e + 1]; i++)
                {
                    double h = v(i, ph[0]), l = v(i, ph[1]), f = v(i, ph[2]);
                    if (h - l < 1000 || f < l + 60 || f > h - 60) continue;   // off-time sample, or the released phase still freewheels
                    x.Add(i); y.Add((f - (h + l) / 2) / (h - l)); bus += h - l; m++;
                }
                if (y.Count < 3) continue;
                double sign = y[y.Count - 1] > y[0] ? 1 : -1;
                for (int k = 0; k + 1 < y.Count; k++)
                {
                    if (!(y[k] * sign < 0 && y[k + 1] * sign >= 0)) continue;
                    double z = x[k] - y[k] / (y[k + 1] - y[k]) * (x[k + 1] - x[k]);
                    for (int q = 0; q < y.Count; q++) { double a = (x[q] - z) / T * 60; if (Math.Abs(a) <= 25) { xy += a * y[q] * sign; xx += a * a; } }
                    break;
                }
            }
            if (xx == 0) return false;
            slope = xy / xx; speed = 1 / T / (bus / m);
            return true;
        }

        public static double? Leak(uint[] slow, uint[] fast)
        {
            double a, b, u, w;
            if (slow == null || fast == null || !Slope(slow, out a, out u) || !Slope(fast, out b, out w) || w < 1.5 * u) return null;
            double leak = a - (b - a) / (w - u) * u;
            return leak > -0.005 && leak < 0.01 ? leak : (double?)null;
        }

        static int[] With(int[] c, int[] start) { var r = (int[])c.Clone(); Array.Copy(start, 0, r, ALIGN, 4); return r; }
        static int[] With(int[] c, int key, int v) { var r = (int[])c.Clone(); r[key] = v; return r; }

        Shot Repeat(int[] c, string kind, int n, string what, int p)   // first failure, or the last good shot
        {
            Use(c);
            Shot h = null;
            for (int i = 0; i < n; i++) { Step(p, what + " (" + (i + 1) + "/" + n + ")"); h = Try(c, kind, both && i % 2 == 1); if (!h.Ok) return h; }
            return h;
        }

        int[] FindStart()
        {
            var c = With(old, MIN, 150);
            int i = 0, g = -1;
            for (int k = 1; other != null && k < Power.Length; k++) if (other[RAMP] == Power[k][1]) i = k;   // the motor already needed this much
            for (; ; )
            {
                int[] cand = With(c, g >= 0 ? Gentle[g] : Power[i]);
                var h = Repeat(cand, "start", 6, "Kalkış deneniyor: hizalama " + P(cand[ALIGN]) + ", kalkış " + P(cand[RAMP]), 5 + 5 * Math.Max(i, g + 1));
                if (h.Ok) { Say("Kalkış ayarı bulundu: hizalama " + P(cand[ALIGN]) + ", kalkış " + P(cand[RAMP]) + ". Altı kalkışın altısı başarılı, akım en çok " + h.Peak.ToString("0.0", Tr) + " A."); return cand; }
                if (Over(h.Fault))
                {
                    if (i > 0) throw new Halt("Az güçte kalkmıyor, çok güçte akım sınırı aşılıyor. Milin serbest döndüğünü ve kabloları kontrol edin.");
                    if (++g >= Gentle.Length) throw new Halt("En düşük kalkış gücünde bile akım 12 A sınırını aşıyor. Motorda ya da kablolarda kısa devre olabilir ya da motorun direnci bu kart için çok düşük.");
                }
                else if (g >= 0) throw new Halt("Az akımla kalkmıyor, daha fazlasında akım sınırı aşılıyor.");
                else
                {
                    if (i + 1 >= Power.Length) throw new Halt("En yüksek güçte de kalkmadı. Üç motor kablosunu, milin serbest döndüğünü ve yükü kontrol edin.");
                    double next = h.Peak * Power[i + 1][1] / Power[i][1];
                    if (next > PEAK_MAX) throw new Halt("Motor kalkamadı ve gücü artırmak akım sınırını aşardı (beklenen " + next.ToString("0.0", Tr) + " A).");
                    i++;
                }
            }
        }

        // The same propeller needs the same power at the same speed (~ rpm^3), so rpm^3 per input watt compares the efficiency of two advances.
        int advDuty;

        int[] FindAdvance(int[] c)   // the slow end first: it also counts at the fast measuring point
        {
            c = BestAdvance(c, ADVLO, ADV_SLOW, new[] { 0, 5, 10, 15 }, "yavaşta", 68);
            return BestAdvance(c, ADVHI, top, new[] { 10, 15, 20, 25 }, "hızlıda", 73);
        }

        int[] BestAdvance(int[] c, int key, int duty, int[] tries, string where, int p)
        {
            var deg = new List<int> { c[key] };
            foreach (int a in tries) if (a != c[key] && (key == ADVLO ? a <= c[ADVHI] : a >= c[ADVLO])) deg.Add(a);
            var w = new double[deg.Count];
            advDuty = duty;
            for (int pass = 0; pass < 2; pass++)          // forth and back: a motor that warms up favours nobody
                for (int j = 0; j < deg.Count; j++)
                {
                    int i = pass == 0 ? j : deg.Count - 1 - j;
                    if (w[i] < 0) continue;
                    Step(p + 2 * pass, "Verimli avans aranıyor, " + where + ": " + deg[i] + "°");
                    var v = With(c, key, deg[i]);
                    Use(v);
                    var h = Try(v, "adv", false);
                    if (h.Ok) w[i] += h.Worth; else w[i] = -1;
                }
            failsInRow = 0;
            if (w[0] <= 0) { Say("Avans " + where + " ölçülemedi, " + c[key] + "° kaldı."); return c; }
            int best = 0;
            for (int i = 1; i < w.Length; i++) if (w[i] > Math.Max(w[best], w[0] * 1.01)) best = i;   // below 1 % is measurement noise
            Say("Avans " + where + " " + deg[best] + "°" + (best == 0 ? " (değişmedi)" : ", verim %" + ((w[best] / w[0] - 1) * 100).ToString("0.0", Tr) + " arttı") + ".");
            return With(c, key, deg[best]);
        }

        public void Session()
        {
            t0 = rig.Now;
            bool keep = false; string stop = null;
            int warn = 0; int[] best = null; int slow = 0, rpmTop = 0;
            try
            {
                var s = rig.S;
                if (s == null || !s.ContainsKey(Keys[0])) throw new Halt("Kart bağlı değil ya da yazılımı motor ayarlarını desteklemiyor.");
                lock (sync) { old = CfgOf(s); cur = old; }
                oldStored = L(s, "mcfg_status") == 1;
                if (L(s, "fault_last") != 0) Say("Karttaki son hata: " + FaultText((int)L(s, "fault_last")) + ".");
                best = FindStart();

                Use(best);
                Shot h = null;
                for (int i = 0; i < (both ? 2 : 1); i++)
                {
                    Step(30 + 5 * i, i == 0 ? "Güç taranıyor" : "Güç ters yönde taranıyor");
                    int had = map.Count;
                    h = Try(best, "map", i == 1);
                    if (h.Ok) { rpmTop = Math.Max(rpmTop, h.RpmTop); if (limit != null) { Say(limit); top = Math.Min(top, map[map.Count - 1].Duty); } }
                    else
                    {
                        warn++;
                        if (prop)   // the propeller stopped it here: no later test may go above the last power that held
                        {
                            top = Math.Min(top, map.Count > had ? map[map.Count - 1].Duty : Sweep[0]);
                            Say("Bundan sonra " + P(top) + " güç üstü denenmeyecek.");
                        }
                    }
                    if (i == 0 && h.Leak != null) lock (sync) leak = h.Leak;
                }
                var full = map.Count > 0 ? map[map.Count - 1] : null;
                if (!prop && full != null && full.Duty >= 300 && full.Mv > 0)
                {
                    // the ramp and sensing speeds scale with KV: correct it only when it is clearly another motor's
                    int kv = (int)(Math.Round(full.Rpm * 1e6 / full.Mv / full.Duty / 10) * 10);
                    if (kv >= 100 && kv <= 5000 && (kv < best[KV] * 0.65 || kv > best[KV] * 1.6))
                    {
                        Say("Kayıtlı KV " + best[KV] + ", ölçülen yaklaşık " + kv + ".");
                        var k = With(best, KV, kv);
                        if (Repeat(k, "start", 4, "Ölçülen KV ile kalkış deneniyor", 42).Ok) best = k;
                        else Say("Ölçülen KV ile kalkış bozuldu, eski KV kaldı.");
                    }
                }

                int lowAt = -1;
                for (int i = 0; i < MinDuty.Length; i++)
                {
                    if (other != null && MinDuty[i] < other[MIN] || MinDuty[i] < 70 && best.Length <= ADVHI) break;   // must also hold with / without the propeller
                    var c = With(best, MIN, MinDuty[i]);
                    h = Repeat(c, "low", 2, "En düşük hız aranıyor: " + P(MinDuty[i]), 45 + 5 * i);
                    if (!h.Ok) break;
                    Say(P(MinDuty[i]) + " duty'de düzgün döndü, " + h.RpmMin + " rpm.");
                    best = c; slow = h.RpmMin; lowAt = i;
                    lock (sync) foreach (var x in shots) if (x.Ok && x.Low != null && x.Cfg[MIN] == MinDuty[i] && !map.Contains(x.Low)) map.Add(x.Low);
                }
                failsInRow = 0;   // failing below the lowest speed is how it is found
                if (prop && lowAt >= 0)   // a gust or a warmer motor must not stall it at the very edge
                {
                    lowAt--; best = With(best, MIN, lowAt < 0 ? 150 : MinDuty[lowAt]); slow = 0;
                    Say("Yük altında takılmasın diye bir basamak pay bırakıldı: en düşük duty " + P(best[MIN]) + ".");
                }

                int[] oldAdv = best;
                if (prop && best.Length > ADVHI && top >= 400) best = FindAdvance(best);

                for (; ; )   // the whole range with the final setting; a lowest duty that is not safe goes one step back
                {
                    int bad = 0;
                    Use(best);
                    for (int i = 0; i < 6; i++) { Step(78 + 3 * i, "Son ayar baştan sona deneniyor (" + (i + 1) + "/6)"); h = Try(best, "top", both && i % 2 == 1); if (h.Ok) rpmTop = Math.Max(rpmTop, h.RpmTop); else bad++; if (bad > 1) break; }
                    if (bad > 0 && best.Length > ADVHI && (best[ADVLO] != oldAdv[ADVLO] || best[ADVHI] != oldAdv[ADVHI]))
                    {
                        best = With(With(best, ADVLO, oldAdv[ADVLO]), ADVHI, oldAdv[ADVHI]); failsInRow = 0;
                        Say("Yeni avansla hızlanma güvenli olmadı, eski avansa dönüldü.");
                        continue;
                    }
                    if (bad > 0 && best[MIN] < 150)
                    {
                        lowAt--; best = With(best, MIN, lowAt < 0 ? 150 : MinDuty[lowAt]); slow = 0; failsInRow = 0;
                        Say("En düşük duty bir adım geri alındı: " + P(best[MIN]) + ".");
                        continue;
                    }
                    warn += bad;
                    if (bad > 1) throw new Halt("Motor kalkıyor ama hızlanırken tekrar tekrar duruyor; bu, uygulamadaki ayarlarla düzelmiyor.");
                    break;
                }
                keep = true;
            }
            catch (Halt e) { stop = e.Message; }
            catch (Exception e) { stop = "Beklenmeyen hata: " + e.Message; }
            finally
            {
                rig.Drive(0, rev);
                string err = null;
                if (!keep && old != null && cur != null && !Same(cur, old)) { Step(95, "Eski ayarlara dönülüyor"); err = Restore(); }
                if (keep)
                {
                    Say("Kaydedildi: hizalama " + P(best[ALIGN]) + ", kalkış " + P(best[RAMP]) + ", en düşük duty " + P(best[MIN]) + (slow > 0 ? " (" + slow + " rpm)" : "") + ", KV " + best[KV] + ".");
                    if (rpmTop > 0) Say("Ulaşılan en yüksek devir " + rpmTop + " rpm.");
                    if (warn == 0) End("ok", "Ayar bulundu ve karta kaydedildi.");
                    else End("warn", "Kalkış ayarı bulundu ve kaydedildi, ama motor hızlanırken " + warn + " kez durdu. Bu, uygulamadaki ayarlarla giderilemedi; dikkatli kullanın.");
                }
                else
                {
                    if (stop != null) Say(stop);
                    End("fail", err != null ? "Ayar tamamlanmadı ve eski ayarlar geri yüklenemedi: " + err + ". \"Motor ayarları\"nı elle kontrol edin."
                        : "Ayar tamamlanmadı. Kartta eski ayarlarınız duruyor.");
                }
                try { save(Json()); } catch { }
            }
        }

        public int[] Found { get { return state == "ok" || state == "warn" ? cur : null; } }
        public Point[] Map { get { lock (sync) return map.ToArray(); } }

        // Motor model from the two sweeps. No load: duty * bus = a + b * rpm. The propeller adds current, and that lowers the speed by
        // r * (extra current): shaft power = extra current * b * rpm. load: extra current per rpm^2. Null when the points cannot tell.
        public static Dictionary<string, object> Model(IEnumerable<Point> off, IEnumerable<Point> on)
        {
            double n = 0, x = 0, y = 0, xx = 0, xy = 0, i0 = 0;
            foreach (var p in off) if (p.Duty >= 200) { double u = p.Duty * p.Mv / 1e6; n++; x += p.Rpm; y += u; xx += (double)p.Rpm * p.Rpm; xy += p.Rpm * u; i0 += p.Ma / 1000.0; }
            double det = n * xx - x * x;
            if (n < 3 || det <= 0) return null;
            double b = (n * xy - x * y) / det, a = (y - b * x) / n; i0 /= n;
            if (b <= 0) return null;
            var d = new Dictionary<string, object> { { "a", a }, { "b", b }, { "i0", i0 }, { "kv", (int)Math.Round(1 / b) } };
            double ii = 0, iv = 0, qq = 0, qi = 0;
            foreach (var p in on)
            {
                double e = p.Ma / 1000.0 - i0, n2 = (double)p.Rpm * p.Rpm;
                if (p.Duty < 200 || e < 0.3) continue;
                ii += e * e; iv += e * (p.Duty * p.Mv / 1e6 - a - b * p.Rpm); qq += n2 * n2; qi += n2 * e;
            }
            double m = 0, c = 0, v = 0, cc = 0, cv = 0;   // supply path: bus voltage against battery current (duty * phase current)
            foreach (var p in on) { double w = p.Duty * p.Ma / 1e6, u = p.Mv / 1000.0; m++; c += w; v += u; cc += w * w; cv += w * u; }
            double dc = m * cc - c * c;
            if (m >= 4 && dc / (m * m) > 0.25) d["rs"] = -(m * cv - c * v) / dc;   // needs currents spread over 0.5 A or more
            if (ii > 0 && iv > 0 && qi > 0) { d["r"] = iv / ii; d["load"] = qi / qq; }
            return d;
        }

        string Restore()   // works after a stop too: nothing is driven
        {
            long t = rig.Now;
            for (; ; rig.Wait(100))
            {
                var s = rig.S;
                if (s != null && L(s, "rpm") == 0 && (L(s, "state") <= 1 || L(s, "state") == 5)) break;
                if (rig.Now - t > 30000) return "kart bağlantısı yok";
            }
            rig.Wait(REST_MS);
            return Save(oldStored ? old : null);
        }

        string Json()
        {
            var d = View(); d["shots"] = shots;
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(d);
        }

        // ---- the one session of the app
        static Tuner now; static BoardRig rigNow; static readonly object gate = new object();
        public static bool Busy { get { var n = now; return n != null && !n.Done; } }

        // name: saved under this name. d, p: propeller in inches, 0 = none
        public static string Begin(Board b, string name, double d, double p, bool bothWays, double supply)
        {
            lock (gate)
            {
                if (Busy) return "Otomatik ayar zaten sürüyor";
                if (b.St == null || !b.Verified || b.FlashBusy) return "Kart bağlı değil";
                if (b.Stop == true) return "Acil dur açık; önce kaldırın";
                if (Program.DriverBusy) return "Sürücü işlemi sürüyor";
                var s = b.Last;
                if (!s.ContainsKey(Keys[0])) return "Karttaki yazılım motor ayarlarını desteklemiyor; önce güncel yazılımı yükleyin";
                if (L(s, "rpm") != 0 || (L(s, "state") > 1 && L(s, "state") != 5)) return "Önce motoru durdurun";
#if GAMEPAD
                Gamepad.SetOwner(false);
#endif
                var r = rigNow = new BoardRig(b);
                bool prop = d > 0;
                var t = now = new Tuner(rigNow, j =>
                {
                    string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "ayar-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"), j);
                }, prop, bothWays, Motors.Cfg(name, !prop), supply);
                Program.Log("Otomatik motor ayarı başladı.");
                new Thread(() => { t.Session(); r.Finish();
                    if (t.Found != null) try { Motors.Put(name, t.Found, prop, d, p, t.Map); } catch (Exception e) { Program.Log("Motor kaydı yazılamadı: " + e.Message); }
                    Program.Log("Otomatik motor ayarı bitti: " + t.title); }) { IsBackground = true }.Start();
                return null;
            }
        }

        public static void Cancel() { var r = rigNow; if (r != null) r.Cancel = true; }
        public static Dictionary<string, object> Current() { var n = now; return n == null ? new Dictionary<string, object> { { "state", "none" } } : n.View(); }
    }

    // Watches normal driving. A stop at low power is repaired here: the lowest duty goes one step up once the motor stands.
    // Every other stop needs the motor to turn to find its cure, so the page offers the automatic setting instead.
    static class Medic
    {
        const int LOW = 200, REST_MS = 3000;
        static readonly int[] Steps = { 60, 70, 80, 100, 120, 150 };
        static readonly object sync = new object();
        static Dictionary<string, object> prev; static int[] fix; static long restAt = -1;
        static string msg = "", action = ""; static int gen;

        static long L(Dictionary<string, object> s, string k) { object v; return s.TryGetValue(k, out v) ? Convert.ToInt64(v) : 0; }
        static void Tell(string m, string a) { msg = m; action = a; gen++; }

        // quiet: nobody drives and nothing else runs. Returns the setting to save now, or null.
        public static int[] Feed(Dictionary<string, object> s, bool quiet, long now)
        {
            lock (sync)
            {
                var p = prev; prev = s;
                if (Tuner.Busy) { fix = null; msg = ""; return null; }
                if (p != null && L(p, "fault") == 0 && L(s, "fault") != 0) Judge(p, s);
                if (fix == null) return null;
                if (!Tuner.Same(Tuner.CfgOf(s), fix) && L(s, "mcfg_duty_min") >= fix[2]) { fix = null; return null; }   // changed by hand meanwhile
                bool rest = quiet && L(s, "state") <= 1 && L(s, "fault") == 0 && L(s, "rpm") == 0;
                if (!rest) restAt = -1; else if (restAt < 0) restAt = now;
                if (!rest || now - restAt < REST_MS) return null;
                var f = fix; fix = null; restAt = -1;
                return f;
            }
        }

        static void Judge(Dictionary<string, object> p, Dictionary<string, object> s)
        {
            long f = L(s, "fault"), st = L(p, "state"), duty = L(p, "duty_permille"), min = L(p, "mcfg_duty_min");
            string at = "%" + (duty / 10.0).ToString("0.#", new System.Globalization.CultureInfo("tr-TR")) + " güçte";
            if (st == 2 || st == 3)
            {
                if (f == 7 || f == 8) Tell("Motor kalkamadı. Kalkış gücü bu motora ya da yüke az geliyor olabilir. Otomatik ayar doğru gücü bulur.", "tune");
                else if (f == 1 || f == 2 || f == 6) Tell("Kalkışta akım sınırı aşıldı. Kalkış gücü bu motora fazla geliyor ya da mil sıkışık. Mil serbestse otomatik ayar doğru gücü bulur.", "tune");
                return;
            }
            if (st != 4) return;
            if ((f == 8 || f == 3 || f == 4) && duty <= LOW && min > 0 && min < 150)
            {
                int next = 150; foreach (int k in Steps) if (k > min) { next = k; break; }
                fix = Tuner.CfgOf(p); fix[2] = next; restAt = -1;
                Tell("Motor " + at + " takıldı. En düşük güç %" + next / 10 + " yapılacak; gazı sıfıra alın, motor durunca kendisi kaydeder.", "");
            }
            else if (f == 8) Tell("Motor " + at + " senkronu kaybetti. Yük ağır ya da avans bu motora uymuyor olabilir. Yükü takılıyken otomatik ayar yapın.", "tune");
            else if (f == 1 || f == 2) Tell("Motor " + at + " akım sınırını aştı. Yük ağır olabilir ya da mil sıkışmıştır. Mil serbestse yükü takılıyken otomatik ayar yapın.", "tune");
        }

        public static void Saved(string err)
        {
            lock (sync) Tell(err == null ? "Motor düşük güçte takıldığı için en düşük güç bir basamak yükseltildi. Eski değeri \"Motor ayarları\"ndan geri yazabilirsiniz." : "En düşük güç yükseltilemedi: " + err, "");
            Program.Log(msg);
        }

        public static Dictionary<string, object> State() { lock (sync) return new Dictionary<string, object> { { "msg", msg }, { "action", action }, { "gen", (long)gen } }; }
    }

    // Tuned motors by name, logs/motorlar.json: { name: { cfg, off / on: { cfg, map }, prop: [inch, pitch] } }
    static class Motors
    {
        static readonly object sync = new object();
        public static string File = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", "motorlar.json");

        static Dictionary<string, object> Read()
        {
            return System.IO.File.Exists(File) ? new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(System.IO.File.ReadAllText(File)) : new Dictionary<string, object>();
        }
        static object Get(object d, string k) { object v; var t = d as Dictionary<string, object>; return t != null && t.TryGetValue(k, out v) ? v : null; }

        public static int[] Cfg(string name, bool withProp)   // null: never tuned that way
        {
            lock (sync)
                try { var c = Get(Get(Get(Read(), name), withProp ? "on" : "off"), "cfg") as System.Collections.ArrayList; return c == null ? null : (int[])c.ToArray(typeof(int)); }
                catch { return null; }   // a damaged file must not stop the tuning
        }

        public static void Put(string name, int[] cfg, bool withProp, double d, double p, Tuner.Point[] map)
        {
            lock (sync)
            {
                Dictionary<string, object> all;
                try { all = Read(); }
                catch { System.IO.File.Copy(File, File + ".bozuk", true); all = new Dictionary<string, object>(); }
                var m = Get(all, name) as Dictionary<string, object> ?? new Dictionary<string, object>();
                m["cfg"] = cfg;
                m[withProp ? "on" : "off"] = new Dictionary<string, object> { { "cfg", cfg }, { "map", map } };
                if (withProp) m["prop"] = new[] { d, p };
                all[name] = m;
                Directory.CreateDirectory(Path.GetDirectoryName(File));
                string tmp = File + ".tmp";
                System.IO.File.WriteAllText(tmp, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(all));
                if (System.IO.File.Exists(File)) System.IO.File.Replace(tmp, File, null); else System.IO.File.Move(tmp, File);
            }
        }

        static List<Tuner.Point> Points(object rec)
        {
            var l = new List<Tuner.Point>(); var a = Get(rec, "map") as System.Collections.ArrayList;
            if (a != null) foreach (var o in a) l.Add(new Tuner.Point { Rev = (bool)Get(o, "Rev"), Duty = (int)Get(o, "Duty"), Rpm = (int)Get(o, "Rpm"), Ma = (int)Get(o, "Ma"), Mv = (int)Get(o, "Mv") });
            return l;
        }

        public static Dictionary<string, object> List()
        {
            lock (sync)
            {
                Dictionary<string, object> all;
                try { all = Read(); foreach (var k in all.Keys) ((Dictionary<string, object>)all[k])["model"] = Tuner.Model(Points(Get(all[k], "off")), Points(Get(all[k], "on"))); }
                catch (Exception e) { return new Dictionary<string, object> { { "error", "Motor kayıtları okunamadı: " + e.Message } }; }
                return new Dictionary<string, object> { { "motors", all } };
            }
        }
    }

#if GAMEPAD
    // DS4 (and clone) over Bluetooth as throttle, once the page hands control to it: left stick = speed, Square = mode, Cross = latched emergency stop.
    // Raw HID reads: the pad sends ~200 reports/s, so a silent link is seen in STALE_MS, long before Windows drops the device.
    static class Gamepad
    {
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid g, string id, int f);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] b, int len, int f);

        const double DEAD = 0.12, RAMP_UP_S = 2.4;  // ramp only upward; release and stick-down act at once
        const int STALE_MS = 200;
        static volatile byte[] rep;   // latest report, swapped whole by the reader
        static long repAt;            // Stopwatch ms of latest report; Interlocked (64-bit, torn on 32-bit)
        static readonly Stopwatch clock = Stopwatch.StartNew();

        static string FindPad()
        {
            Guid hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
            int len;
            if (CM_Get_Device_Interface_List_SizeW(out len, ref hid, null, 0) != 0 || len < 2) return null;
            var b = new char[len];
            if (CM_Get_Device_Interface_ListW(ref hid, null, b, len, 0) != 0) return null;
            foreach (var p in new string(b).Split('\0'))
            {
                string q = p.ToLowerInvariant();
                // DS4 only (05C4, 09CC, USB dongle 0BA0): a DualSense shares Sony's VID but has another report layout (X = e-stop would be misread)
                bool sony = q.Contains("vid&0002054c") || q.Contains("vid_054c");
                bool ds4 = q.Contains("pid&05c4") || q.Contains("pid_05c4") || q.Contains("pid&09cc") || q.Contains("pid_09cc") || q.Contains("pid&0ba0") || q.Contains("pid_0ba0");
                if (sony && ds4) return p;
            }
            return null;
        }

        static void Reader()
        {
            var buf = new byte[1024];
            for (; ; )
            {
                string path = FindPad();
                if (path == null) { Thread.Sleep(1000); continue; }
                var h = Native.CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { Thread.Sleep(1000); continue; }
                Program.Log("Oyun kolu bağlandı (sol çubuk yukarı = gaz, X = acil dur).");
                bool dongle = path.ToLowerInvariant().Contains("0ba0");
                try
                {
                    using (var fs = new FileStream(h, FileAccess.Read, 1, false))
                        for (; ; )
                        {
                            int n = fs.Read(buf, 0, buf.Length);
                            if (dongle && n > 31 && (buf[31] & 0x04) != 0) continue;   // Sony USB dongle keeps reporting after its pad is gone
                            if (n >= 10 && (buf[0] == 0x01 || buf[0] == 0x11)) { var r = new byte[10]; Array.Copy(buf, buf[0] == 0x11 ? 2 : 0, r, 0, 10); OnReport(r); }
                        }
                }
                catch { }
                Program.Log("Oyun kolu ayrıldı.");
                Thread.Sleep(500);
            }
        }

        // Emergency stop is taken from every report: the 30 ms control loop below could miss a short tap.
        static void OnReport(byte[] r)
        {
            Interlocked.Exchange(ref repAt, clock.ElapsedMilliseconds); rep = r;
            if ((r[5] & 0x20) != 0 && board.Stop != true) { board.SetStop(true); Program.Log("Kol: ACİL DUR. Kaldırmak için sayfadaki düğmeyi kullanın."); }
        }

        public static bool Owns { get { return padOwns; } }

        // Why the motor cannot follow the stick now, null if it can. While set, the command is zero and the stick must be centred
        // again; without it "Hızı koru" would keep its old speed through a fault or a lost board.
        static string Blocked(Board b)
        {
            if (b.FlashBusy) return "Yazılım yükleniyor";
            if (b.Stop == true) return "Acil dur açık: sayfadaki düğmeyle kaldırın";
            object st, arm; var l = b.Last;
            if (b.St == null || !b.Verified || !l.TryGetValue("state", out st)) return "Kart bağlı değil";
            if ((long)st == 5) return "Motor hata nedeniyle durdu";
            if ((long)st <= 1 && l.TryGetValue("arm_flags", out arm) && ((long)arm & 3) != 3) return "Potansiyometreyi sıfıra getirin";
            return null;
        }

        static volatile bool active, padOwns, holdMode;   // padOwns: page button "Kol"; app always starts in "Uygulama"
        static volatile int outCmd;
        static volatile string note = "", block = "";   // block: from Blocked(), shown before note
        static Board board;

        // Page asks to hand control to the pad or back to the app.
        public static string SetOwner(bool pad)
        {
            if (pad && Tuner.Busy) return "Otomatik ayar sürüyor";
            byte[] r = rep;
            if (pad && (r == null || clock.ElapsedMilliseconds - Interlocked.Read(ref repAt) >= STALE_MS)) return "Kol bağlı değil";
            padOwns = pad;
            Program.Log(pad ? "Kontrol kolda." : "Kontrol uygulamada.");
            return "";
        }

        public static void Run(Board b)
        {
            board = b;
            new Thread(Reader) { IsBackground = true }.Start();
            bool armed = false, sqPrev = false, owned = false, centred = false; double outv = 0;
            double floor = 0;   // command (0..1) of the slowest speed the motor really turns (min duty); 0 until the motor reaches it
            bool follow = false;   // start phase: command follows the real speed until the stick lifts duty above min
            const double HOLD_FULL_S = 4.0;   // hold mode: full stick changes speed by full scale in this time
            long prev = clock.ElapsedMilliseconds;
            for (; ; )
            {
                Thread.Sleep(20);   // really ~31 ms with the default Windows timer, so the ramps use the measured time
                long nowMs = clock.ElapsedMilliseconds;
                double dt = Math.Min(0.1, (nowMs - prev) / 1000.0); prev = nowMs;
                try
                {
                    byte[] r = rep;   // r[2] left stick Y (0 = up), r[5] bit4 Square, bit5 Cross
                    bool fresh = r != null && clock.ElapsedMilliseconds - Interlocked.Read(ref repAt) < STALE_MS;
                    if (!fresh && padOwns) { padOwns = false; Program.Log("Kol: veri kesildi, motor durduruldu, kontrol uygulamaya geçti."); }
                    bool sq = fresh && (r[5] & 0x10) != 0;
                    if (sq && !sqPrev && padOwns)
                    {
                        if (outv > 0) note = "Mod değişimi için önce motoru durdurun";
                        else { holdMode = !holdMode; note = ""; Program.Log(holdMode ? "Kol modu: Hızı koru." : "Kol modu: Bırakınca dur."); }
                    }
                    sqPrev = sq;
                    if (!padOwns)
                    {
                        if (owned) { b.SetCmd(true, (int)b.Src, 0); b.Reverse = false; }   // hand back to the page with zero, forward
                        owned = active = armed = false; outv = 0; outCmd = 0; note = block = ""; continue;
                    }
                    owned = true;
                    double up = (128 - r[2]) / 128.0;
                    double st = Math.Sign(up) * Math.Max(0, Math.Min(1, (Math.Abs(up) - DEAD) / (1 - DEAD)));
                    // after a stop, a flash or taking control, the stick must come back to centre before it drives
                    string why = Blocked(b);
                    if (why != null) armed = false;
                    else if (st == 0) armed = true;
                    block = why ?? (armed ? "" : "Sürmek için çubuğu ortaya bırakın");
                    if (!armed) { outv = 0; st = 0; }
                    // outv >= 0 is the speed in the current direction; s is the stick seen in that direction
                    double s = b.Reverse ? -st : st;
                    if (outv == 0 && st == 0) centred = true;
                    if (outv == 0 && s < 0)
                    {
                        // direction changes only from a stopped motor, and only after the stick was centred at zero speed
                        if (centred && Stopped(b)) { b.Reverse = !b.Reverse; s = -s; Program.Log(b.Reverse ? "Kol: yön GERİ." : "Kol: yön İLERİ."); }
                        else s = 0;
                    }
                    if (holdMode)
                    {
                        double nv = outv + s * dt / HOLD_FULL_S;
                        if (floor > 0 && s < 0 && nv < floor) nv = 0;   // below the slowest speed the stick would do nothing: stop
                        outv = Math.Max(0, Math.Min(1, nv));
                    }
                    else outv = s <= 0 ? 0 : Math.Min(floor + s * (1 - floor), outv + dt / RAMP_UP_S);   // release = stop at once
                    double scale = b.Src == 2 ? 15000 : 850, here = AtMin(b, scale);
                    // Start phase only: at min duty the motor already turns faster than a small command, so the command
                    // follows the real speed until the stick lifts duty above min. Never later: when slowing down the
                    // duty also sits at min while the motor coasts, and following then would pull the target back up.
                    if (outv == 0) { floor = 0; follow = true; }
                    else if (follow && here > 0) { outv = Math.Max(outv, here); floor = Math.Max(floor, here); }
                    else if (follow && here < 0) follow = false;
                    if (outv > 0) { centred = false; note = ""; }
                    active = outv > 0;
                    outCmd = (int)(outv * (b.Src == 2 ? 15000 : 850));   // same full scale as the page slider
                    b.SetCmd(true, (int)b.Src, outCmd);
                }
                catch { if (owned) { b.SetCmd(true, (int)b.Src, 0); b.Reverse = false; } padOwns = owned = active = false; outv = 0; outCmd = 0; }
            }
        }

        // Command value (0..1 of scale) the motor really runs at while in RUN at min duty;
        // -1 in RUN above min duty (the command is in charge), 0 when not in RUN yet
        static double AtMin(Board b, double scale)
        {
            var l = b.Last; object st, rpm, du;
            if (!l.TryGetValue("state", out st) || !l.TryGetValue("rpm", out rpm) || !l.TryGetValue("duty_permille", out du)) return 0;
            if ((long)st != 4) return 0;
            object dm;
            if ((long)du > (l.TryGetValue("mcfg_duty_min", out dm) ? (long)dm : 150) + 5) return -1;   // older firmware: fixed 150 permille
            return Math.Min(1, (b.Src == 2 ? (long)rpm : (long)du) / scale);
        }

        static bool Stopped(Board b)
        {
            var l = b.Last; object st, rpm;
            return l.TryGetValue("state", out st) && l.TryGetValue("rpm", out rpm) && (long)st <= 1 && (long)rpm == 0;   // WAIT_ARM or IDLE, not turning
        }

        public static Dictionary<string, object> State()
        {
            byte[] r = rep;
            bool fresh = r != null && clock.ElapsedMilliseconds - Interlocked.Read(ref repAt) < STALE_MS;
            var d = new Dictionary<string, object> { { "connected", fresh }, { "owner", padOwns ? "pad" : "app" }, { "hold", holdMode },
                { "active", active }, { "value", (long)outCmd }, { "src", (long)(board != null ? board.Src : 1) }, { "note", block != "" ? block : note },
                { "reverse", board != null && board.Reverse } };
            if (fresh) { var a = new long[10]; for (int i = 0; i < 10; i++) a[i] = r[i]; d["r"] = a; }
            return d;
        }

        static string Res(string name)
        {
            using (var st = typeof(Gamepad).Assembly.GetManifestResourceStream(name))
            using (var rd = new StreamReader(st, Encoding.UTF8)) return rd.ReadToEnd();
        }

        // The page comes from this exe, not from the board's flash: a board with older firmware gets the current page too.
        static byte[] page;
        public static byte[] Page()
        {
            if (page != null) return page;
            string html = Res("dashboard.html").Replace("<script src=\"stlink.js\"></script>", "<script>\n" + Res("stlink.js") + "\n</script>");
            return page = Encoding.UTF8.GetBytes(html.Insert(html.LastIndexOf("</body>"), Res("gamepad_panel.html") + Res("runs_panel.html") + Res("tune_panel.html")));
        }
    }
#endif

    // Records one motor run (start to stop) after the user arms it, then asks where to save it (.html, .xlsx or .csv).
    static class Recorder
    {
        public static readonly string[] Cols = { "state", "rpm", "rpm_target", "duty_permille", "cmd_value", "src", "pot_permille",
            "current_ma", "vbus_mv", "temp_c10", "reversed", "starts", "catches", "demag_steps", "advance_deg", "fault", "limit_flags" };
        const int TAIL_MS = 1500, MAX_MS = 30 * 60 * 1000;
        static volatile bool armed;
        static StringBuilder cur; static DateTime t0, lastActive, lastFeed;
        static readonly List<Dictionary<string, object>> runs = new List<Dictionary<string, object>>();   // this session's recordings, newest first
        static string lastDir;

        public static void Arm(bool on) { armed = on; Program.Log(on ? "Kayıt hazır: motor durunca nereye kaydedileceği sorulacak." : "Kayıt iptal edildi."); }

        static bool Active(Dictionary<string, object> s)
        {
            object st, rpm;
            long state = s.TryGetValue("state", out st) ? (long)st : 0;
            return (state >= 2 && state <= 4) || (s.TryGetValue("rpm", out rpm) && (long)rpm > 0);   // STARTING, SPIN_WAIT, RUN or still turning
        }

        static readonly object sync = new object();

        // UI timer: closes a run whose board went away (Feed is not called then)
        public static void Idle() { lock (sync) if (cur != null && (DateTime.Now - lastFeed).TotalMilliseconds > 3000) Close(); }

        public static void Feed(Dictionary<string, object> s) { lock (sync) FeedLocked(s); }

        static void FeedLocked(Dictionary<string, object> s)
        {
            var now = DateTime.Now;
            if (cur != null && (now - lastFeed).TotalMilliseconds > 3000) Close();   // board was gone for a while
            lastFeed = now;
            bool act = Active(s);
            if (cur == null)
            {
                if (!armed || !act) return;
                cur = new StringBuilder("t_ms," + string.Join(",", Cols) + "\n");
                t0 = now; lastActive = now;
            }
            int t = (int)(now - t0).TotalMilliseconds;
            cur.Append(t);
            foreach (var c in Cols) { object v; cur.Append(',').Append(s.TryGetValue(c, out v) ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : ""); }
            cur.Append('\n');
            if (act) lastActive = now;
            else if ((now - lastActive).TotalMilliseconds > TAIL_MS) Close();
            if (cur != null && t > MAX_MS) Close();
        }

        static void Close()
        {
            string name = "kosu-" + t0.ToString("yyyyMMdd-HHmmss") + ".csv";
            var run = new Dictionary<string, object> { { "id", name }, { "csv", cur.ToString() }, { "saved", "" } };
            cur = null; armed = false;
            lock (runs) { runs.Insert(0, run); if (runs.Count > 50) runs.RemoveAt(50); }
            Program.OnUi(() => Save(run));
        }

        static void Save(Dictionary<string, object> run)
        {
            using (var d = new SaveFileDialog())
            {
                d.Title = "Motor durdu: koşu kaydı nereye kaydedilsin?";
                d.Filter = "Grafikli rapor, tarayıcıda açılır (*.html)|*.html|Excel çalışma kitabı (*.xlsx)|*.xlsx|CSV dosyası, sadece veri (*.csv)|*.csv";
                d.FileName = Path.ChangeExtension((string)run["id"], ".html");
                d.InitialDirectory = lastDir ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (d.ShowDialog(Program.Owner) != DialogResult.OK) { Program.Log("Koşu kaydı diske yazılmadı (Kayıtlar sekmesinde duruyor)."); return; }
                try
                {
                    string id = Path.GetFileNameWithoutExtension((string)run["id"]);
                    if (d.FilterIndex == 3) File.WriteAllText(d.FileName, (string)run["csv"]);
                    else if (d.FilterIndex == 1) File.WriteAllText(d.FileName, Report(id, (string)run["csv"]), new UTF8Encoding(false));
                    else RunXlsx.Write(d.FileName, Path.GetFileNameWithoutExtension((string)run["id"]), (string)run["csv"]);
                    lastDir = Path.GetDirectoryName(d.FileName); run["saved"] = d.FileName;
                    Program.Log("Koşu kaydedildi: " + d.FileName);
                }
                catch (Exception e) { MessageBox.Show(Program.Owner, "Kaydedilemedi: " + e.Message, "BLDC ESC", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        // Stand-alone page with the same charts as the Kayıtlar tab, data embedded; opens in any browser
        public static string Report(string id, string csv)
        {
            string panel;
            using (var st = typeof(Recorder).Assembly.GetManifestResourceStream("runs_panel.html"))
            using (var rd = new StreamReader(st, Encoding.UTF8)) panel = rd.ReadToEnd();
            string data = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new Dictionary<string, object> { { "name", id }, { "csv", csv } });
            return "<!DOCTYPE html><html lang=\"tr\"><head><meta charset=\"utf-8\"><title>Motor koşusu " + id + "</title><style>" +
                ":root{--bg:#eef0f2;--card:#fff;--line:#d3d7dc;--text:#1f2328;--mute:#5b636d;--blue:#1d5fa7;--red:#c62828;--green:#1e7a3a;--amber:#a86400}" +
                "body{font:14px 'Segoe UI',Tahoma,sans-serif;background:var(--bg);color:var(--text);margin:0;padding:16px}" +
                ".card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:12px 14px}h2{font-size:18px}" +
                "header,#rvArm,#runsView .rv-list,#rvCsv{display:none!important}#runsView .rv-wrap{grid-template-columns:1fr!important}" +
                "</style></head><body><header><button id=\"tabDash\"></button><button id=\"tabScope\"></button><button id=\"estop\"></button></header>" +
                "<main></main><section id=\"scopeView\"></section><script>const $ = id => document.getElementById(id); window.RV_EMBED = " + data + ";</script>" +
                panel + "</body></html>";
        }

        public static string Csv(string id)
        {
            lock (runs) foreach (var r in runs) if ((string)r["id"] == id) return (string)r["csv"];
            return null;
        }

        public static Dictionary<string, object> State()
        {
            var list = new List<object>();
            lock (runs) foreach (var r in runs) list.Add(new Dictionary<string, object> { { "id", r["id"] }, { "saved", r["saved"] } });
            return new Dictionary<string, object> { { "armed", armed }, { "recording", cur != null }, { "runs", list } };
        }
    }

    // Writes a run as an .xlsx: "Grafikler" sheet with line charts over a "Veri" sheet. Plain OOXML, no Office needed.
    static class RunXlsx
    {
        static readonly string[] StateTr = { "Gazın sıfırlanması bekleniyor", "Hazır", "Kalkış", "Motorun durması bekleniyor", "Çalışıyor", "Durduruldu" };
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
        const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
            NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
            NsPkg = "http://schemas.openxmlformats.org/package/2006/relationships",
            NsC = "http://schemas.openxmlformats.org/drawingml/2006/chart",
            NsA = "http://schemas.openxmlformats.org/drawingml/2006/main",
            Head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

        static string Esc(string s) { return System.Security.SecurityElement.Escape(s); }
        static string Col(int i) { string s = ""; for (i++; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s; return s; }

        // one output column: header and how to compute it from a csv row (null = empty cell, string = text)
        class C { public string H; public Func<Func<string, double>, object> F; public C(string h, Func<Func<string, double>, object> f) { H = h; F = f; } }

        static readonly C[] Cols = {
            new C("Zaman (s)", g => g("t_ms") / 1000.0),
            new C("Devir (rpm)", g => g("rpm")),
            new C("Hedef devir (rpm)", g => g("rpm_target") > 0 ? (object)g("rpm_target") : null),
            new C("Duty (%)", g => g("duty_permille") / 10.0),
            new C("Faz akımı (A)", g => g("current_ma") / 1000.0),
            new C("Bara gerilimi (V)", g => g("vbus_mv") > 0 ? (object)(g("vbus_mv") / 1000.0) : null),
            new C("Sıcaklık (°C)", g => g("temp_c10") / 10.0),
            new C("İlerletme (°)", g => g("advance_deg")),
            new C("Durum", g => { int s = (int)g("state"); return s >= 0 && s < StateTr.Length ? StateTr[s] : s.ToString(); }),
            new C("Yön", g => g("reversed") > 0 ? "Ters" : "İleri"),
            new C("Hata kodu", g => g("fault")),
            new C("Gaz komutu", g => g("cmd_value")),
            new C("Komut kaynağı", g => g("src")),
            new C("Pot (‰)", g => g("pot_permille")),
            new C("Kalkış sayısı", g => g("starts")),
            new C("Yakalama", g => g("catches")),
            new C("Demag adımı", g => g("demag_steps")),
            new C("Sınır bayrakları", g => g("limit_flags")),
        };

        static string Cell(string r, object v, int style)
        {
            string s = style > 0 ? " s=\"" + style + "\"" : "";
            if (v == null) return "";
            if (v is string) return "<c r=\"" + r + "\" t=\"inlineStr\"" + s + "><is><t>" + Esc((string)v) + "</t></is></c>";
            return "<c r=\"" + r + "\"" + s + "><v>" + Convert.ToDouble(v).ToString("R", Inv) + "</v></c>";
        }

        // series: {header column letter, y column, x column}; points: markers only (XY cloud) instead of a line
        static string Chart(string title, string xTitle, string yTitle, int last, string xCol, string[] yCols, string[] colors, bool points)
        {
            var sb = new StringBuilder(Head);
            sb.Append("<c:chartSpace xmlns:c=\"" + NsC + "\" xmlns:a=\"" + NsA + "\" xmlns:r=\"" + NsRel + "\"><c:roundedCorners val=\"0\"/><c:chart>");
            sb.Append(Title(title, 1200)).Append("<c:autoTitleDeleted val=\"0\"/><c:plotArea><c:layout/><c:scatterChart><c:scatterStyle val=\"lineMarker\"/><c:varyColors val=\"0\"/>");
            for (int i = 0; i < yCols.Length; i++)
            {
                string y = yCols[i], col = colors[i];
                sb.Append("<c:ser><c:idx val=\"" + i + "\"/><c:order val=\"" + i + "\"/><c:tx><c:strRef><c:f>Veri!$" + y + "$1</c:f></c:strRef></c:tx>");
                if (points) sb.Append("<c:spPr><a:ln><a:noFill/></a:ln></c:spPr><c:marker><c:symbol val=\"circle\"/><c:size val=\"3\"/><c:spPr><a:solidFill><a:srgbClr val=\"" + col + "\"/></a:solidFill><a:ln><a:noFill/></a:ln></c:spPr></c:marker>");
                else sb.Append("<c:spPr><a:ln w=\"19050\"><a:solidFill><a:srgbClr val=\"" + col + "\"/></a:solidFill></a:ln></c:spPr><c:marker><c:symbol val=\"none\"/></c:marker>");
                sb.Append("<c:xVal><c:numRef><c:f>Veri!$" + xCol + "$2:$" + xCol + "$" + last + "</c:f></c:numRef></c:xVal>");
                sb.Append("<c:yVal><c:numRef><c:f>Veri!$" + y + "$2:$" + y + "$" + last + "</c:f></c:numRef></c:yVal><c:smooth val=\"0\"/></c:ser>");
            }
            sb.Append("<c:axId val=\"1\"/><c:axId val=\"2\"/></c:scatterChart>");
            sb.Append(Axis(1, 2, "b", xTitle)).Append(Axis(2, 1, "l", yTitle));
            sb.Append("</c:plotArea>");
            if (yCols.Length > 1) sb.Append("<c:legend><c:legendPos val=\"b\"/><c:overlay val=\"0\"/></c:legend>");
            sb.Append("<c:plotVisOnly val=\"1\"/><c:dispBlanksAs val=\"gap\"/></c:chart></c:chartSpace>");
            return sb.ToString();
        }

        static string Title(string t, int sz)
        {
            return "<c:title><c:tx><c:rich><a:bodyPr/><a:p><a:pPr><a:defRPr sz=\"" + sz + "\" b=\"1\"/></a:pPr><a:r><a:rPr lang=\"tr-TR\" sz=\"" + sz + "\" b=\"1\"/><a:t>" + Esc(t) + "</a:t></a:r></a:p></c:rich></c:tx><c:overlay val=\"0\"/></c:title>";
        }

        static string Axis(int id, int cross, string pos, string title)
        {
            return "<c:valAx><c:axId val=\"" + id + "\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"" + pos + "\"/>" +
                "<c:majorGridlines><c:spPr><a:ln><a:solidFill><a:srgbClr val=\"E3E6E9\"/></a:solidFill></a:ln></c:spPr></c:majorGridlines>" + Title(title, 900) +
                "<c:numFmt formatCode=\"General\" sourceLinked=\"1\"/><c:majorTickMark val=\"out\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"low\"/>" +
                "<c:crossAx val=\"" + cross + "\"/><c:crosses val=\"autoZero\"/><c:crossBetween val=\"midCat\"/></c:valAx>";
        }

        public static void Write(string path, string id, string csv)
        {
            var lines = csv.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var head = lines[0].Split(',');
            var ix = new Dictionary<string, int>();
            for (int i = 0; i < head.Length; i++) ix[head[i]] = i;
            int n = lines.Length - 1, last = n + 1;

            var data = new StringBuilder(Head + "<worksheet xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
            data.Append("<col min=\"1\" max=\"" + Cols.Length + "\" width=\"16\" customWidth=\"1\"/></cols><sheetData><row r=\"1\">");
            for (int c = 0; c < Cols.Length; c++) data.Append(Cell(Col(c) + "1", Cols[c].H, 1));
            data.Append("</row>");
            double dur = 0, maxRpm = 0, maxI = 0; bool rev = false;
            for (int r = 1; r <= n; r++)
            {
                var f = lines[r].Split(',');
                Func<string, double> g = k => { int i; double v; return ix.TryGetValue(k, out i) && i < f.Length && double.TryParse(f[i], System.Globalization.NumberStyles.Float, Inv, out v) ? v : 0; };
                data.Append("<row r=\"" + (r + 1) + "\">");
                for (int c = 0; c < Cols.Length; c++) data.Append(Cell(Col(c) + (r + 1), Cols[c].F(g), 0));
                data.Append("</row>");
                dur = g("t_ms") / 1000.0; maxRpm = Math.Max(maxRpm, g("rpm")); maxI = Math.Max(maxI, g("current_ma") / 1000.0); rev |= g("reversed") > 0;
            }
            data.Append("</sheetData></worksheet>");

            // chart sheet: title, one-line summary, then a 2-wide grid of charts
            string summary = string.Format(Inv, "Süre {0:0.0} s · En yüksek devir {1:0} rpm · En yüksek faz akımı {2:0.00} A · Yön {3}", dur, maxRpm, maxI, rev ? "Ters" : "İleri");
            string charts = Head + "<worksheet xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\"><sheetData><row r=\"1\">" + Cell("A1", "Motor koşusu " + id, 2) +
                "</row><row r=\"2\">" + Cell("A2", summary, 0) + "</row></sheetData><drawing r:id=\"rId1\"/></worksheet>";

            var defs = new[] {
                new { T = "Devir", X = "Zaman (s)", Y = "rpm", XC = "A", YC = new[] { "B", "C" }, K = new[] { "1D5FA7", "E8A33D" }, P = false },
                new { T = "Duty", X = "Zaman (s)", Y = "%", XC = "A", YC = new[] { "D" }, K = new[] { "2E7D32" }, P = false },
                new { T = "Faz akımı", X = "Zaman (s)", Y = "A", XC = "A", YC = new[] { "E" }, K = new[] { "C62828" }, P = false },
                new { T = "Bara gerilimi", X = "Zaman (s)", Y = "V", XC = "A", YC = new[] { "F" }, K = new[] { "00838F" }, P = false },
                new { T = "Sıcaklık", X = "Zaman (s)", Y = "°C", XC = "A", YC = new[] { "G" }, K = new[] { "EF6C00" }, P = false },
                new { T = "Devir – duty", X = "Duty (%)", Y = "rpm", XC = "D", YC = new[] { "B" }, K = new[] { "1D5FA7" }, P = true },
            };
            var dr = new StringBuilder(Head + "<xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"" + NsA + "\">");
            var drRels = new StringBuilder(Head + "<Relationships xmlns=\"" + NsPkg + "\">");
            for (int i = 0; i < defs.Length; i++)
            {
                int c0 = (i % 2) * 9, r0 = 3 + (i / 2) * 20;
                dr.Append("<xdr:twoCellAnchor><xdr:from><xdr:col>" + c0 + "</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>" + r0 + "</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>" +
                    "<xdr:to><xdr:col>" + (c0 + 9) + "</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>" + (r0 + 19) + "</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>" +
                    "<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"" + (i + 2) + "\" name=\"Grafik " + (i + 1) + "\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>" +
                    "<xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm><a:graphic><a:graphicData uri=\"" + NsC + "\">" +
                    "<c:chart xmlns:c=\"" + NsC + "\" xmlns:r=\"" + NsRel + "\" r:id=\"rId" + (i + 1) + "\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor>");
                drRels.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"" + NsRel + "/chart\" Target=\"../charts/chart" + (i + 1) + ".xml\"/>");
            }
            dr.Append("</xdr:wsDr>"); drRels.Append("</Relationships>");

            var ct = new StringBuilder(Head + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/drawings/drawing1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>");
            for (int i = 0; i < defs.Length; i++) ct.Append("<Override PartName=\"/xl/charts/chart" + (i + 1) + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.chart+xml\"/>");
            ct.Append("</Types>");

            var parts = new List<KeyValuePair<string, string>> {
                new KeyValuePair<string, string>("[Content_Types].xml", ct.ToString()),
                new KeyValuePair<string, string>("_rels/.rels", Head + "<Relationships xmlns=\"" + NsPkg + "\"><Relationship Id=\"rId1\" Type=\"" + NsRel + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"),
                new KeyValuePair<string, string>("xl/workbook.xml", Head + "<workbook xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\"><sheets>" +
                    "<sheet name=\"Grafikler\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Veri\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>"),
                new KeyValuePair<string, string>("xl/_rels/workbook.xml.rels", Head + "<Relationships xmlns=\"" + NsPkg + "\">" +
                    "<Relationship Id=\"rId1\" Type=\"" + NsRel + "/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "<Relationship Id=\"rId2\" Type=\"" + NsRel + "/worksheet\" Target=\"worksheets/sheet2.xml\"/>" +
                    "<Relationship Id=\"rId3\" Type=\"" + NsRel + "/styles\" Target=\"styles.xml\"/></Relationships>"),
                new KeyValuePair<string, string>("xl/styles.xml", Head + "<styleSheet xmlns=\"" + NsMain + "\">" +
                    "<fonts count=\"3\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"14\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
                    "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                    "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                    "<cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
                    "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs>" +
                    "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>"),
                new KeyValuePair<string, string>("xl/worksheets/sheet1.xml", charts),
                new KeyValuePair<string, string>("xl/worksheets/_rels/sheet1.xml.rels", Head + "<Relationships xmlns=\"" + NsPkg + "\"><Relationship Id=\"rId1\" Type=\"" + NsRel + "/drawing\" Target=\"../drawings/drawing1.xml\"/></Relationships>"),
                new KeyValuePair<string, string>("xl/worksheets/sheet2.xml", data.ToString()),
                new KeyValuePair<string, string>("xl/drawings/drawing1.xml", dr.ToString()),
                new KeyValuePair<string, string>("xl/drawings/_rels/drawing1.xml.rels", drRels.ToString()),
            };
            for (int i = 0; i < defs.Length; i++)
                parts.Add(new KeyValuePair<string, string>("xl/charts/chart" + (i + 1) + ".xml", Chart(defs[i].T, defs[i].X, defs[i].Y, last, defs[i].XC, defs[i].YC, defs[i].K, defs[i].P)));

            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (var p in parts)
                    using (var w = new StreamWriter(zip.CreateEntry(p.Key).Open(), new UTF8Encoding(false))) w.Write(p.Value);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    class MainForm : Form
    {
        readonly Label state = new Label(), info = new Label();
        readonly TextBox log = new TextBox();
        readonly Button open = new Button(), install = new Button(), remove = new Button(), close = new Button(), flash = new Button(), erase = new Button();
        readonly ProgressBar bar = new ProgressBar();
        readonly Label pct = new Label();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        public MainForm()
        {
            Text = "BLDC ESC"; ClientSize = new Size(600, 432); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; Font = new Font("Segoe UI", 9.5f); BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            var head = new Panel { BackColor = Color.FromArgb(23, 26, 31) };
            head.SetBounds(0, 0, 600, 84);
            state.SetBounds(20, 14, 560, 32); state.Font = new Font("Segoe UI Semibold", 14f); state.AutoEllipsis = true;
            info.SetBounds(21, 48, 558, 22); info.ForeColor = Color.FromArgb(200, 206, 214); info.AutoEllipsis = true;
            head.Controls.Add(state); head.Controls.Add(info);
            open.SetBounds(20, 102, 180, 38); open.Text = "Tarayıcıda aç"; Flat(open, true);
            flash.SetBounds(210, 102, 180, 38); flash.Text = "Yazılım yükle..."; Flat(flash, false);
            erase.SetBounds(400, 102, 180, 38); erase.Text = "Yazılımı sil"; Flat(erase, false);
            bar.SetBounds(20, 152, 500, 8); bar.Maximum = 100; bar.Visible = false;
            pct.SetBounds(530, 146, 50, 20); pct.TextAlign = ContentAlignment.MiddleRight; pct.ForeColor = Color.DimGray; pct.Visible = false;
            log.SetBounds(20, 172, 560, 190); log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = Color.FromArgb(245, 246, 248); log.BorderStyle = BorderStyle.None; log.TabStop = false;
            install.SetBounds(20, 378, 150, 36); install.Text = "Sürücüyü kur"; Flat(install, false);
            remove.SetBounds(180, 378, 210, 36); remove.Text = "Sürücüyü kaldır ve çık"; Flat(remove, false);
            close.SetBounds(480, 378, 100, 36); close.Text = "Kapat"; Flat(close, false);
            flash.Click += (a, b) => Program.FlashClicked();
            erase.Click += (a, b) => Program.EraseClicked();
            open.Click += (a, b) => Program.OpenBrowserPublic();
            install.Click += (a, b) => Program.InstallClicked();
            remove.Click += (a, b) => Program.RemoveClicked();
            close.Click += (a, b) => Close();
            Controls.AddRange(new Control[] { head, open, flash, erase, bar, pct, log, install, remove, close });
            timer.Interval = 400; timer.Tick += (a, b) => Program.Tick(this); timer.Start();
        }

        static void Flat(Button b, bool primary)
        {
            b.FlatStyle = FlatStyle.Flat; b.UseVisualStyleBackColor = false; b.Cursor = Cursors.Hand;
            b.BackColor = primary ? Color.FromArgb(28, 95, 196) : Color.White; b.ForeColor = primary ? Color.White : Color.FromArgb(23, 26, 31);
            b.FlatAppearance.BorderColor = primary ? b.BackColor : Color.FromArgb(198, 203, 210);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(23, 79, 165) : Color.FromArgb(245, 246, 248);
        }

        public void AddLog(string l) { log.AppendText(l + Environment.NewLine); }

        public void SetState(string st, Color c, string inf, bool canRemove, bool canInstall)
        {
            if (state.Text != st) state.Text = st;
            if (state.ForeColor != c) state.ForeColor = c;
            if (info.Text != inf) info.Text = inf;
            remove.Enabled = canRemove; install.Enabled = canInstall;
        }

        public void SetFlash(bool busy, int pct)
        {
            flash.Enabled = !busy; erase.Enabled = !busy;
            bar.Visible = this.pct.Visible = busy;
            if (bar.Value != pct) bar.Value = Math.Max(0, Math.Min(100, pct));
            string t = "%" + pct;
            if (this.pct.Text != t) this.pct.Text = t;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Program.OnClosing(e);
            base.OnFormClosing(e);
        }
    }

    static class Program
    {
        const string Waiting = @"<!DOCTYPE html><html lang=""tr""><head><meta charset=""utf-8""><title>BLDC ESC</title><style>
body{font:15px Segoe UI,sans-serif;background:#f1f2f4;color:#171a1f;display:flex;align-items:center;justify-content:center;min-height:90vh;margin:0}
.c{background:#fff;padding:28px 36px;border-radius:12px;border:1px solid #dfe2e6;max-width:540px}
button{font:600 15px Segoe UI,sans-serif;padding:10px 22px;border:0;border-radius:8px;background:#1c5fc4;color:#fff;cursor:pointer}
button:disabled{opacity:.5}.m{color:#5f6773}.b2{background:#fff;color:#171a1f;border:1px solid #c6cbd2}
.fb{height:10px;background:#e6e8eb;border-radius:5px;overflow:hidden;margin:10px 0 4px}.fb i{display:block;height:100%;width:0;background:#1d5fa7}.bad{color:#c62828}</style></head><body><div class=""c""><h2>BLDC ESC</h2>
<p id=""m"">Kart bekleniyor...</p>
<div id=""drv"" style=""display:none""><p><b>ST-Link sürücüsü bu bilgisayarda kurulu değil.</b> Uygulama sürücüyü kurabilir; işiniz bitince
""Sürücüyü Kaldır ve Çık"" düğmesiyle tamamen kaldırabilirsiniz. Windows kurulum ve kaldırma sırasında yönetici izni ister.</p>
<button id=""inst"">Sürücüyü Kur</button><p id=""dm"" class=""m""></p></div>
<p class=""m"">ST-Link'i bilgisayara, SWD kablosunu karta takın; kart beslenmiş olsun.</p>
<div id=""fl"" style=""display:none;border-top:1px solid #e3e6e9;padding-top:6px""><p>Kartta arayüzü taşıyan yazılım yoksa yazılım dosyasını (.elf, .hex ya da .bin) seçip karta yükleyebilirsiniz.</p>
<button id=""flb"" class=""b2"">Yazılım Yükle</button> <button id=""erb"" class=""b2"">Yazılımı Sil</button><input type=""file"" id=""ff"" accept="".elf,.hex,.bin"" hidden>
<div class=""fb""><i id=""fbi""></i></div><p id=""fm"" class=""m""></p></div></div>
<script>
const $=id=>document.getElementById(id);let wasBusy=false;
$('inst').onclick=()=>fetch('/api/driver',{method:'POST',headers:{'X-ESC':'1'},body:JSON.stringify({action:'install'})});
$('flb').onclick=()=>{$('ff').value='';$('ff').click();};
$('erb').onclick=async()=>{if(!confirm('Karttaki yazılımın tamamı ve kayıtlı motor ayarları silinecek. Kart, yeniden yazılım yüklenene kadar çalışmaz. Silinsin mi?'))return;
const j=await (await fetch('/api/erase',{method:'POST',headers:{'X-ESC':'1'},body:'{}'})).json();if(j.error){$('fm').className='m bad';$('fm').textContent=j.error;}};
$('ff').onchange=async()=>{const f=$('ff').files[0];if(!f)return;
if(!confirm(f.name+' karta yüklenecek. Karttaki yazılım silinir ve kart yeniden başlar. Yükleme bitene kadar ST-Link kablosunu çıkarmayın. Devam edilsin mi?'))return;
$('fm').className='m';$('fm').textContent='Gönderiliyor...';
try{const j=await (await fetch('/api/flash',{method:'POST',headers:{'X-ESC':'1','X-File-Name':encodeURIComponent(f.name)},body:await f.arrayBuffer()})).json();
if(j.error){$('fm').className='m bad';$('fm').textContent=j.error;}}catch(e){$('fm').className='m bad';$('fm').textContent='Gönderilemedi';}};
setInterval(async()=>{try{const s=await (await fetch('/api/status')).json();
$('m').textContent=s.error||'Kart bulundu';const d=s.driver||{};
$('drv').style.display=d.present?'none':'';$('inst').disabled=d.busy;$('dm').textContent=d.msg||'';
const fl=s.flash;if(fl){$('fl').style.display=d.present?'':'none';$('flb').disabled=$('erb').disabled=fl.busy;
if(fl.busy||wasBusy){$('fbi').style.width=fl.pct+'%';$('fm').textContent=fl.msg;$('fm').className=fl.busy||fl.ok?'m':'m bad';}wasBusy=fl.busy;}
if(s.ui)location.reload();}catch(e){$('m').textContent='Uygulama kapalı.';}},700);
</script></body></html>";

        static Board board = new Board();
        static JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        static ManualResetEvent quit = new ManualResetEvent(false);
        static DateTime byeAt = DateTime.MaxValue;
        static bool pageEver;
        static string url;
        static bool drvAtStart, drvOurs; static volatile bool drvBusy;
        public static bool DriverBusy { get { return drvBusy; } }
        static string drvMsg = "";

        static Dictionary<string, object> DriverInfo()
        {
            return new Dictionary<string, object> { { "present", Driver.InStore() }, { "preexisting", drvAtStart }, { "ours", drvOurs },
                { "busy", drvBusy }, { "msg", drvMsg } };
        }

        static MainForm form;
        static volatile bool exitNow, closeRequested;
        static readonly List<string> pending = new List<string>();

        public static Form Owner { get { return form; } }
        public static void OnUi(Action a) { var f = form; if (f != null && f.IsHandleCreated) f.BeginInvoke(a); }

        public static void Log(string m)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + m;
            lock (pending) pending.Add(line);
        }

        static void CloseApp()
        {
            var f = form;
            if (f != null && f.IsHandleCreated) f.BeginInvoke(new Action(() => f.Close()));
        }

        static void DriverAction(string action)
        {
            lock (board.Lock)   // StartJob checks DriverBusy under the same lock
            {
                if (drvBusy) return;
                if (Tuner.Busy) { closeRequested = false; drvMsg = "Otomatik ayar sürüyor; bitince yeniden deneyin."; Log(drvMsg); return; }
                if (board.FlashBusy) { closeRequested = false; drvMsg = "Yazılım yükleme ya da silme sürüyor; bitince yeniden deneyin."; Log(drvMsg); return; }
                drvBusy = true;
            }
            new Thread(() =>
            {
                try
                {
                    if (action == "install")
                    {
                        drvMsg = "Windows yönetici izni istiyor, onaylayın...";
                        Log("Sürücü kuruluyor...");
                        int rc = Driver.RunElevated("--install-driver");
                        if (rc == 0 && Driver.InStore()) { drvOurs = true; drvMsg = "Sürücü kuruldu, kart aranıyor..."; Log("Sürücü kuruldu."); }
                        else { drvMsg = rc == -2 ? "Kurulum iptal edildi." : "Kurulum başarısız (kod " + rc + ")."; Log(drvMsg); }
                    }
                    else if (action == "remove")
                    {
                        drvMsg = "Windows yönetici izni istiyor, onaylayın...";
                        Log("Sürücü kaldırılıyor...");
                        board.Release(120);
                        int rc = Driver.RunElevated("--remove-driver");
                        if ((rc == 0 || rc == 3010) && !Driver.AnyInStore())
                        {
                            drvOurs = false; drvMsg = rc == 3010 ? "Sürücü kaldırıldı; tamamen kalkması için bilgisayarı yeniden başlatın. Uygulama kapanıyor." : "Sürücü kaldırıldı. Uygulama kapanıyor.";
                            Log("Sürücü kaldırıldı, kapanılıyor.");
                            Thread.Sleep(2000);
                            exitNow = true; CloseApp();
                        }
                        else
                        {
                            drvMsg = rc == -2 ? "Kaldırma iptal edildi." : "Kaldırma başarısız (kod " + rc + ").";
                            Log(drvMsg);
                            board.Release(0);
                        }
                    }
                }
                finally { drvBusy = false; }
            }) { IsBackground = true }.Start();
        }

        public static void OnClosing(FormClosingEventArgs e)
        {
            if (exitNow) return;
            if (drvBusy) { e.Cancel = true; Log("Sürücü işlemi sürüyor, bitince kapatın."); return; }
            if (Tuner.Busy && e.CloseReason != CloseReason.WindowsShutDown) { e.Cancel = true; closeRequested = false; Tuner.Cancel(); Log("Otomatik ayar durduruluyor, eski ayarlar geri yükleniyor; bitince kapatın."); return; }
            if (board.FlashBusy) { e.Cancel = true; closeRequested = false; Log("Yazılım yükleme ya da silme sürüyor, bitmeden kapatılamaz."); return; }
            if (drvOurs && Driver.InStore() && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing)
            {
                e.Cancel = true;
                var r = MessageBox.Show(form, "Bu oturumda kurulan ST-Link sürücüsü kaldırılsın mı?\n\nEvet: sürücüyü kaldır ve kapat\nHayır: sürücü kalsın, kapat\nİptal: uygulama açık kalsın",
                    "BLDC ESC", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Yes) DriverAction("remove");
                else if (r == DialogResult.No) { exitNow = true; CloseApp(); }
                else closeRequested = false;
            }
        }

        public static void RemoveClicked()
        {
            if (!Driver.AnyInStore() || drvBusy || board.FlashBusy) return;
            if (!drvOurs && MessageBox.Show(form, "Bu sürücü uygulama açılmadan önce de bilgisayarda vardı. STM32CubeIDE gibi programlar onu kullanıyor olabilir; kaldırılırsa onlar da ST-Link'i göremez.\n\nYine de kaldırılsın mı?",
                    "BLDC ESC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            DriverAction("remove");
        }

        public static void FlashClicked()
        {
            if (board.FlashBusy) return;
            string path;
            using (var d = new OpenFileDialog())
            {
                d.Title = "Karta yüklenecek yazılımı seçin";
                d.Filter = "STM32 yazılımı (*.elf;*.hex;*.bin)|*.elf;*.hex;*.bin|Tüm dosyalar (*.*)|*.*";
                if (d.ShowDialog(form) != DialogResult.OK) return;
                path = d.FileName;
            }
            byte[] data;
            try
            {
                if (new FileInfo(path).Length > (8 << 20)) throw new Exception("Dosya çok büyük");
                data = File.ReadAllBytes(path);
                FwImage.Parse(data, path);
            }
            catch (Exception e) { MessageBox.Show(form, e.Message, "BLDC ESC", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            if (MessageBox.Show(form, Path.GetFileName(path) + " karta yüklenecek.\n\nKarttaki yazılım silinir, motor dönüyorsa durur ve kart yeniden başlar. Yükleme bitene kadar ST-Link kablosunu çıkarmayın.\n\nDevam edilsin mi?",
                    "BLDC ESC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string err = board.StartFlash(data, path);
            if (err != null) MessageBox.Show(form, err, "BLDC ESC", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void EraseClicked()
        {
            if (board.FlashBusy) return;
            if (MessageBox.Show(form, "Karttaki yazılımın tamamı ve kayıtlı motor ayarları silinecek (bütün flash).\n\nMotor dönüyorsa durur. Kart, yeniden yazılım yüklenene kadar çalışmaz. İşlem yaklaşık 15 saniye sürer; bitene kadar ST-Link kablosunu çıkarmayın.\n\nSilinsin mi?",
                    "BLDC ESC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string err = board.StartErase();
            if (err != null) MessageBox.Show(form, err, "BLDC ESC", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void Tick(MainForm f)
        {
            lock (pending) { foreach (var l in pending) f.AddLog(l); pending.Clear(); }
            Recorder.Idle();
            bool busy = board.FlashBusy;
            f.SetFlash(busy, board.FlashPct);
            bool inStore = Driver.InStore();
            string e = board.Error, title, detail = null;
            Color c = Color.FromArgb(255, 157, 157);
            if (busy) { title = board.FlashKind; detail = board.FlashMsg; c = Color.FromArgb(143, 184, 255); }
            else if (e == "") { title = "Kart Bağlı"; c = Color.FromArgb(111, 220, 151); }
            else if (e.Contains("arayüzü taşıyan")) { title = "Kartta Yazılım Yok"; detail = "Yazılım Yükle düğmesiyle karta yazılım yükleyebilirsiniz."; c = Color.FromArgb(255, 210, 122); }
            else if (e.Contains("beklenen yazılım yok")) { title = "Tanınmayan Yazılım"; detail = "Karttaki yazılım bu uygulamayla çalışmıyor. Yazılım Yükle ile güncel yazılımı yükleyin."; c = Color.FromArgb(255, 210, 122); }
            else if (e.Contains("sürücüsü kurulu değil")) { title = "Sürücü Kurulu Değil"; detail = "ST-Link takılı. Bağlanmak için Sürücüyü Kur düğmesine basın."; c = Color.FromArgb(255, 210, 122); }
            else if (e.Contains("takılı değil")) { title = "ST-Link Takılı Değil"; detail = "ST-Link'i bilgisayara, SWD kablosunu karta takın; kart beslenmiş olsun."; c = Color.FromArgb(213, 217, 223); }
            else if (e.Contains("bırakıldı")) { title = "ST-Link Başka Bir Araçta"; detail = "Birazdan kendiliğinden yeniden bağlanılacak."; c = Color.FromArgb(213, 217, 223); }
            else if (e == "Bağlanılıyor" || e == board.FlashKind) { title = "Bağlanılıyor..."; c = Color.FromArgb(213, 217, 223); }
            else { title = "Bağlantı Hatası"; detail = e; }
            f.SetState(title, c, detail ?? ("Adres: " + url),
                Driver.AnyInStore() && !drvBusy && !busy, !inStore && !drvBusy && !busy);
        }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                if (args.Length > 0 && args[0] == "--install-driver") return Driver.Install();
                if (args.Length > 0 && args[0] == "--remove-driver") return Driver.Remove();
            }
            catch { return -3; }
            Application.EnableVisualStyles();
            drvAtStart = Driver.InStore();
            TcpListener srv = null;
            int port = 0;
            for (int p = 8765; p < 8775 && srv == null; p++)
            {
                try { srv = new TcpListener(IPAddress.Loopback, p); srv.Start(); Native.NoInherit(srv.Server); port = p; }
                catch (SocketException)
                {
                    srv = null;
                    if (Ping(p)) { url = "http://127.0.0.1:" + p + "/"; OpenBrowser(); return 0; }
                    if (PingText(p).Contains("bldc-esc")) { MessageBox.Show("BLDC ESC uygulamasının eski bir sürümü açık. Önce onu kapatın, sonra bunu yeniden açın.", "BLDC ESC", MessageBoxButtons.OK, MessageBoxIcon.Warning); return 1; }
                }
            }
            if (srv == null) { MessageBox.Show("Boş port bulunamadı (8765-8774).", "BLDC ESC"); return 1; }
            url = "http://127.0.0.1:" + port + "/";
            Log("Uygulama başladı. ST-Link takılınca tarayıcı kendiliğinden açılır.");
            string lastErr = null;
            board.Attached += () => { Log("Kart bulundu."); if ((DateTime.Now - board.PageSeen).TotalSeconds > 3) OpenBrowser(); };
            new Thread(board.Run) { IsBackground = true }.Start();
            new Thread(() => Serve(srv)) { IsBackground = true }.Start();
            new Thread(Watch) { IsBackground = true }.Start();
#if GAMEPAD
            new Thread(() => Gamepad.Run(board)) { IsBackground = true }.Start();
#endif
            new Thread(() =>
            {
                for (; ; ) { string e = board.Error; if (e != lastErr) { lastErr = e; if (e != "" && !board.FlashBusy && e != "Bağlanılıyor") Log(e); } Thread.Sleep(300); }
            }) { IsBackground = true }.Start();
            if (!drvAtStart) { Log("ST-Link sürücüsü kurulu değil: tarayıcıdaki ya da buradaki 'Sürücüyü kur' düğmesine basın."); OpenBrowser(); }
            form = new MainForm();
            Application.Run(form);
            board.Shutdown();
            try { srv.Stop(); } catch { }
            return 0;
        }

        static void Watch()
        {
            for (; ; )
            {
                Thread.Sleep(500);
                if (closeRequested || Tuner.Busy) continue;   // the tuner stops by itself when the page is gone and first puts the old settings back
                double idle = (DateTime.Now - board.PageSeen).TotalSeconds;
                bool bye = pageEver && DateTime.Now > byeAt && idle > 3, gone = pageEver && board.IdleMs > 120000;   // the gamepad may drive while a hidden tab sleeps
                if (bye || gone)
                {
                    Log(bye ? "Tarayıcı sekmesi kapandı, uygulama kapanıyor." : "Sayfa 2 dakikadır açık değil, uygulama kapanıyor.");
                    closeRequested = true; pageEver = false; byeAt = DateTime.MaxValue;
                    CloseApp();
                }
            }
        }

#if GAMEPAD
        const string AppId = "bldc-esc-kol";   // the build without gamepad answers "bldc-esc"
#else
        const string AppId = "bldc-esc";
#endif
        static bool Ping(int port) { return PingText(port).Contains(AppId); }

        static string PingText(int port)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/api/ping");
                req.Timeout = 800;
                using (var r = new StreamReader(req.GetResponse().GetResponseStream())) return r.ReadToEnd();
            }
            catch { return ""; }
        }

        public static void OpenBrowserPublic() { OpenBrowser(); }
        public static void InstallClicked() { DriverAction("install"); }

        static void OpenBrowser()
        {
            try
            {
                string chrome = null;
                foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe"))
                        if (k != null && k.GetValue("") != null) { chrome = (string)k.GetValue(""); break; }
                }
                if (chrome != null && File.Exists(chrome)) { var pr = Process.Start(new ProcessStartInfo(chrome, url) { UseShellExecute = true }); if (pr != null) pr.Dispose(); }
                else { var pr = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); if (pr != null) pr.Dispose(); }
            }
            catch (Exception e) { Log("Tarayıcı açılamadı: " + e.Message + "  Adresi elle açın: " + url); }
        }

        static void Serve(TcpListener srv)
        {
            for (; ; )
            {
                TcpClient c;
                try { c = srv.AcceptTcpClient(); } catch { return; }
                Native.NoInherit(c.Client);
                ThreadPool.QueueUserWorkItem(_ => Handle(c));
            }
        }

        static void Handle(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = 5000;
                    var ns = c.GetStream();
                    var head = new MemoryStream();
                    int b, m = 0;
                    while (m < 4 && (b = ns.ReadByte()) >= 0) { head.WriteByte((byte)b); m = (b == '\r' || b == '\n') ? m + 1 : 0; if (head.Length > 16384) return; }
                    string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] rl = lines[0].Split(' ');
                    if (rl.Length < 2) return;
                    string method = rl[0], path = rl[1];
                    int len = 0;
                    string host = "", token = "", fname = "", page = "";
                    foreach (var l in lines)
                    {
                        if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(l.Substring(15).Trim(), out len);
                        else if (l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = l.Substring(5).Trim().ToLowerInvariant();
                        else if (l.StartsWith("X-ESC:", StringComparison.OrdinalIgnoreCase)) token = l.Substring(6).Trim();
                        else if (l.StartsWith("X-Page:", StringComparison.OrdinalIgnoreCase)) page = l.Substring(7).Trim();
                        else if (l.StartsWith("X-File-Name:", StringComparison.OrdinalIgnoreCase)) fname = Uri.UnescapeDataString(l.Substring(12).Trim());
                    }
                    bool upload = method == "POST" && path == "/api/flash";
                    if (upload) c.ReceiveTimeout = 30000;
                    var body = new byte[Math.Max(0, Math.Min(len, upload ? 8 << 20 : 65536))];
                    int got = 0;
                    while (got < body.Length) { int r = ns.Read(body, got, body.Length - got); if (r <= 0) break; got += r; }
                    string hn = host.Contains(":") ? host.Substring(0, host.LastIndexOf(':')) : host;
                    if (hn != "127.0.0.1" && hn != "localhost") { Send(ns, 403, "text/plain", Encoding.ASCII.GetBytes("forbidden"), false); return; }
                    if (method == "POST" && path != "/api/bye" && token != "1") { Send(ns, 403, "text/plain", Encoding.ASCII.GetBytes("forbidden"), false); return; }
                    if (upload)
                    {
                        string err = got != len ? "Dosya eksik geldi" : len > (8 << 20) ? "Dosya çok büyük" : board.StartFlash(body, fname);
                        Json(ns, new Dictionary<string, object> { { "error", err ?? "" } });
                        return;
                    }
                    Dictionary<string, object> req = null;
                    if (got > 0) { try { req = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body, 0, got)); } catch { } }
                    if (req == null) req = new Dictionary<string, object>();
                    Route(ns, method, path, req, page);
                }
                catch { }
            }
        }

        static int Num(Dictionary<string, object> r, string k, int def)
        {
            object v;
            if (!r.TryGetValue(k, out v) || v == null) return def;
            try { return (int)Math.Round(Convert.ToDouble(v)); } catch { return def; }
        }

        static bool Flag(Dictionary<string, object> r, string k, bool def)
        {
            object v;
            if (!r.TryGetValue(k, out v) || v == null) return def;
            return v is bool ? (bool)v : Convert.ToDouble(v) != 0;
        }

        static double Real(Dictionary<string, object> req, string k)
        {
            object v; return req.TryGetValue(k, out v) && (v is int || v is decimal || v is double) ? Convert.ToDouble(v) : 0;
        }

        static void Route(Stream ns, string method, string path, Dictionary<string, object> req, string page)
        {
            if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                byte[] gz = board.UiGz;
#if GAMEPAD
                if (gz != null) { Send(ns, 200, "text/html; charset=utf-8", Gamepad.Page(), false); return; }
#endif
                if (gz != null) Send(ns, 200, "text/html; charset=utf-8", gz, true);
                else Send(ns, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Waiting), false);
                return;
            }
#if GAMEPAD
            if (path == "/api/pad")
            {
                if (method == "POST" && req.ContainsKey("owner")) { string err = Gamepad.SetOwner(req["owner"] as string == "pad"); var st = Gamepad.State(); st["error"] = err; Json(ns, st); return; }
                Json(ns, Gamepad.State()); return;
            }
#endif
            if (path == "/api/runs" || path.StartsWith("/api/runs?"))
            {
                if (method == "POST" && req.ContainsKey("arm")) Recorder.Arm(Flag(req, "arm", false));
                int q = path.IndexOf("?f=");
                if (method == "GET" && q > 0)
                {
                    string csv = Recorder.Csv(Uri.UnescapeDataString(path.Substring(q + 3)));
                    if (csv == null) Send(ns, 404, "text/plain", Encoding.ASCII.GetBytes("yok"), false);
                    else Send(ns, 200, "text/csv; charset=utf-8", Encoding.UTF8.GetBytes(csv), false);
                    return;
                }
                Json(ns, Recorder.State()); return;
            }
            if (path == "/api/ping") { Json(ns, AppId); return; }
            if (path == "/api/status")
            {
                pageEver = true; byeAt = DateTime.MaxValue;
                var s = board.Status(page); s["ui"] = board.UiGz != null; s["driver"] = DriverInfo(); s["medic"] = Medic.State();
                Json(ns, s); return;
            }
            if (method == "GET" && path == "/api/motors") { Json(ns, Motors.List()); return; }
            if (method == "GET" && path == "/api/tune") { Json(ns, Tuner.Current()); return; }
            if (method != "POST") { Send(ns, 404, "application/json", Encoding.ASCII.GetBytes("{}"), false); return; }
            if (path == "/api/tune")
            {
                string err = null;
                if (Flag(req, "stop", false)) Tuner.Cancel();
                else
                {
                    bool prop = Flag(req, "prop_on", false);
                    double d = Real(req, "d"), p = Real(req, "p");
                    string name = ((req.ContainsKey("name") ? req["name"] as string : null) ?? "").Trim();
                    if (prop == Flag(req, "prop_off", false)) err = "Pervanenin takılı mı sökülü mü olduğunu seçin";
                    else if (!Flag(req, "fixed", false)) err = "Önce motorun sabit olduğunu onaylayın";
                    else if (name == "" || name.Length > 40) err = "Motora 1-40 harflik bir ad verin";
                    else if (prop && !(d >= 2 && d <= 30 && p >= 1 && p <= 30)) err = "Pervane ölçülerini inç olarak yazın, örneğin 9 ve 6";
                    else if (prop && !(Real(req, "supply") >= 1 && Real(req, "supply") <= 200)) err = "Güç kaynağının kaç amper verebildiğini yazın; üzerindeki etikette yazar";
                    else err = Tuner.Begin(board, name, prop ? d : 0, prop ? p : 0, Flag(req, "both", !prop), Real(req, "supply"));
                }
                var t = Tuner.Current(); t["error"] = err ?? ""; Json(ns, t); return;
            }
            if (Tuner.Busy && path != "/api/stop" && path != "/api/bye")   // nothing else may drive, save or take the ST-Link now
            {
                if (path == "/api/cmd") Json(ns, board.Status()["control"]);
                else Json(ns, new Dictionary<string, object> { { "error", "Otomatik ayar sürüyor" } });
                return;
            }
            switch (path)
            {
                case "/api/cmd":
#if GAMEPAD
                    if (Gamepad.Owns) { Json(ns, board.Status()["control"]); return; }   // the pad drives: a page or second tab must not interfere
#endif
                    board.SetCmd(Flag(req, "enabled", false), Num(req, "src", 1), Num(req, "value", 0), page); Json(ns, board.Status()["control"]); return;
                case "/api/gains": board.GainsSet = new uint[] { (uint)Math.Max(0, Math.Min(500, Num(req, "kp", 25))), (uint)Math.Max(0, Math.Min(5000, Num(req, "ki", 333))) }; Json(ns, new object()); return;
                case "/api/sim":
                    if (req.ContainsKey("wind")) board.WindSet = (uint)Math.Max(0, Math.Min(100, Num(req, "wind", 0)));
                    if (req.ContainsKey("pot")) { int pv = Num(req, "pot", -1); board.PotSet = pv < 0 ? 0u : (uint)Math.Min(1000, pv) + 1u; }
                    Json(ns, new object()); return;
                case "/api/stop": board.SetStop(Flag(req, "stop", true)); Json(ns, new Dictionary<string, object> { { "stop", board.Stop == true } }); return;
                case "/api/release": board.Release(Num(req, "seconds", 30)); Json(ns, new object()); return;
                case "/api/driver":
                    object act;
                    req.TryGetValue("action", out act);
                    DriverAction(act as string);
                    Json(ns, DriverInfo()); return;
                case "/api/motor":
                    {
                        var k = new[] { "pole_pairs", "kv", "duty_min", "align_duty", "ramp_duty", "ramp_start_us", "ramp_decay" };
                        if (req.ContainsKey("adv_low") && req.ContainsKey("adv_high")) k = (string.Join(",", k) + ",adv_low,adv_high").Split(',');
                        string err = board.StartMotor(Flag(req, "reset", false) ? null : Array.ConvertAll(k, n => Num(req, n, -1)));
                        Json(ns, new Dictionary<string, object> { { "error", err ?? "" } });
                        return;
                    }
                case "/api/erase":
                    {
                        string err = board.StartErase();
                        Json(ns, new Dictionary<string, object> { { "error", err ?? "" } });
                        return;
                    }
                case "/api/bye": byeAt = DateTime.Now.AddSeconds(4); Json(ns, new object()); return;
                case "/api/scope":
                    object res;
                    try { res = board.Scope(Num(req, "decim", 1), Num(req, "trig", 0), Num(req, "n", 1024)); }
                    catch (Exception e) { res = new Dictionary<string, object> { { "error", e.Message } }; }
                    Json(ns, res); return;
            }
            Send(ns, 404, "application/json", Encoding.ASCII.GetBytes("{}"), false);
        }

        static void Json(Stream ns, object o) { Send(ns, 200, "application/json", Encoding.UTF8.GetBytes(json.Serialize(o)), false); }

        static void Send(Stream ns, int code, string type, byte[] body, bool gzip)
        {
            var h = new StringBuilder();
            h.Append("HTTP/1.1 ").Append(code).Append(code == 200 ? " OK" : code == 403 ? " Forbidden" : " Not Found").Append("\r\n");
            h.Append("Content-Type: ").Append(type).Append("\r\n");
            if (gzip) h.Append("Content-Encoding: gzip\r\n");
            h.Append("Cache-Control: no-store\r\nConnection: close\r\nContent-Length: ").Append(body.Length).Append("\r\n\r\n");
            byte[] hb = Encoding.ASCII.GetBytes(h.ToString());
            ns.Write(hb, 0, hb.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }
    }
}
