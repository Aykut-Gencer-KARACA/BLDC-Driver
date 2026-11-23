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
        static readonly string[] Files = { "stlink_dbg_winusb.inf", "STLinkDbgWinUSB_x64.cat", "amd64__WdfCoInstaller01009.dll", "amd64__WinUSBCoInstaller2.dll" };
        static string Pnputil { get { return Path.Combine(Environment.SystemDirectory, "pnputil.exe"); } }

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
            try
            {
                foreach (var pattern in new[] { "bldc-esc-driver-*", "bldc-esc-surucu-*" })
                    foreach (var old in Directory.GetDirectories(Path.GetTempPath(), pattern))
                        try { Directory.Delete(old, true); } catch { }
            }
            catch { }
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
                string o;
                int rc = Pnp("/add-driver \"" + Path.Combine(dir, Files[0]) + "\" /install", out o);
                return rc == 0 || rc == 3010 || rc == 259 ? 0 : rc;
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        public static int Remove()
        {
            string o;
            Pnp("/enum-drivers", out o);
            int rc = 0, found = 0;
            foreach (var block in Regex.Split(o.Replace("\r", ""), @"\n\s*\n"))
            {
                if (block.IndexOf("stlink_dbg_winusb.inf", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var m = Regex.Match(block, @"oem\d+\.inf", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                found++;
                string x;
                int r = Pnp("/delete-driver " + m.Value + " /uninstall /force", out x);
                if (r != 0 && r != 3010) rc = r;
            }
            return found == 0 ? 0 : rc;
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
            byte[] v = Raw(new byte[] { 0xF1 }, 6, null);
            int w = (v[0] << 8) | v[1];
            int ver = w >> 12, jtag = (w >> 6) & 0x3F;
            if (ver == 2 && jtag < 15) throw new Exception("ST-Link yazılımı çok eski (J" + jtag + "); STM32CubeProgrammer ile güncelleyin");
            byte mode = Raw(new byte[] { 0xF5 }, 2, null)[0];
            if (mode == 0x00) Raw(new byte[] { 0xF3, 0x07 }, 0, null);
            if (mode == 0x02) Raw(new byte[] { 0xF2, 0x21 }, 0, null);
            byte[] r = Raw(new byte[] { 0xF2, 0x30, 0xA3 }, 2, null);
            if (r[0] != 0x80) throw new Exception("SWD bağlantısı kurulamadı (kart besleniyor mu, SWD kablosu takılı mı?)");
            if (ver == 2 && jtag >= 22) Raw(new byte[] { 0xF2, 0x43, 0x00 }, 2, null);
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
            if (!halted) throw new Exception("İşlemci durdurulamadı");
            st.Write32(DBG_APB1FZ, R(st, DBG_APB1FZ) | (1u << 11) | (1u << 12));
            opt = R(st, OPTCR);
            if (((opt >> 8) & 0xFF) != 0xAA) throw new Exception("Kartta okuma koruması (RDP) açık; önce STM32CubeProgrammer ile kaldırılmalı");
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
                if ((opt & (1u << (16 + s))) == 0) throw new Exception("Flash sektör " + s + " yazmaya karşı korumalı");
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
            if (end > FwImage.FlashBase + sizeKb * 1024) throw new Exception("Dosya bu kartın flash'ına sığmıyor (" + sizeKb + " kB)");

            int s0 = -1, s1 = -1;
            for (int s = 0; s < 12; s++)
            {
                uint a = FwImage.FlashBase + SectorStart[s], b = FwImage.FlashBase + SectorStart[s + 1];
                if (a < end && b > img.Base) { if (s0 < 0) s0 = s; s1 = s; }
            }
            for (int s = s0; s <= s1; s++)
                if ((opt & (1u << (16 + s))) == 0) throw new Exception("Flash sektör " + s + " yazmaya karşı korumalı");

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
            "catches", "demag_steps", "advance_deg", "beep_toggles", "arm_flags" };

        public readonly object Lock = new object();
        public StLink St;
        public uint[] Dir;
        public byte[] UiGz;
        public string Error = "Bağlanılıyor";
        public bool Verified;
        public Dictionary<string, object> Last = new Dictionary<string, object>();
        public bool Enabled; public uint Src = 1, Value, Hb; bool written = true;
        public bool? Stop;
        public uint[] GainsSet; public uint? WindSet, PotSet;
        public Dictionary<string, object> Gains, Sim;
        public DateTime PageSeen = DateTime.MinValue, PausedUntil = DateTime.MinValue;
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
                Thread.Sleep(50);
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
            UiGz = gz; Dir = f; Stop = null;
        }

        void Tick()
        {
            uint app = Dir[2], cmd = Dir[4];
            bool hasStop = Dir[5] >= 20;
            bool alive = Enabled && (DateTime.Now - PageSeen).TotalMilliseconds < 500;
            uint[] v = St.Read32(app, Math.Min((int)Dir[3] / 4, Fields.Length));
            var s = new Dictionary<string, object>();
            for (int k = 0; k < v.Length; k++) s[Fields[k]] = (long)v[k];
            if (v.Length > 10) s["temp_c10"] = (long)(int)v[10];
            Verified = v[0] == APP_MAGIC && v[1] == APP_VERSION;
            if (!Verified) throw new Exception("Kartta beklenen yazılım yok; yazma kapalı");
            if (hasStop)
            {
                uint word = St.Read32(cmd + 16, 1)[0];
                if (Stop == null) Stop = word == STOP_MAGIC;
                uint want = Stop.Value ? STOP_MAGIC : 0;
                if (word != want) St.Write32(cmd + 16, want);
            }
            else Stop = false;
            if (Stop.Value) { Enabled = false; alive = false; }
            if (alive) { Hb++; St.Write32(cmd, CMD_MAGIC, Src, Value, Hb); }
            else if (written) St.Write32(cmd, 0, 0, 0, Hb);
            written = alive;
            if (Dir[9] != 0)
            {
                if (GainsSet != null) { St.Write32(Dir[9], GainsSet); GainsSet = null; }
                uint[] g = St.Read32(Dir[9], 2);
                Gains = new Dictionary<string, object> { { "kp", (long)g[0] }, { "ki", (long)g[1] } };
            }
            if (Dir[10] != 0)
            {
                if (WindSet != null) { St.Write32(Dir[10] + 20, WindSet.Value); WindSet = null; }
                if (PotSet != null) { St.Write32(Dir[10] + 28, PotSet.Value); PotSet = null; }
                uint[] w = St.Read32(Dir[10] + 20, 3);
                Sim = new Dictionary<string, object> { { "wind", (long)w[0] }, { "wind_now", (long)w[1] }, { "pot", w[2] >= 1 && w[2] <= 1001 ? (long)w[2] - 1 : -1L } };
            }
            Last = s;
        }

        public Dictionary<string, object> Status()
        {
            PageSeen = DateTime.Now;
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
            FwImage img;
            try { img = FwImage.Parse(file, name); }
            catch (Exception e) { return e.Message; }
            return StartJob("Yazılım yükleniyor: " + Path.GetFileName(name ?? "") + " (" + img.Kind + ", " + ((img.Data.Length + 1023) / 1024) + " kB)",
                "Yazılım Yükleniyor", (st, rep) => Flasher.Write(st, img, rep));
        }

        public string StartErase()
        {
            return StartJob("Karttaki yazılım siliniyor", "Yazılım Siliniyor", Flasher.Erase);
        }

        string StartJob(string logLine, string busyText, Action<StLink, Action<int, string>> job)
        {
            lock (Lock)
            {
                if (FlashBusy) return "Zaten bir yükleme ya da silme işlemi sürüyor";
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

        public void SetCmd(bool en, int src, int value)
        {
            if (src != 1 && src != 2) src = 1;
            value = Math.Max(0, Math.Min(src == 1 ? 850 : 30000, value));
            if (en && !Enabled) value = 0;
            Enabled = en; Src = (uint)src; Value = (uint)value;
            PageSeen = DateTime.Now;
        }

        public void SetStop(bool on) { Stop = on; if (on) { Enabled = false; Value = 0; } }

        public void Release(double sec)
        {
            PausedUntil = DateTime.Now.AddSeconds(Math.Max(0, Math.Min(120, sec)));
            Drop();
            Error = "ST-Link başka bir araca bırakıldı";
        }

        public object Scope(int decim, int trig, int n)
        {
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
            Text = "BLDC ESC"; ClientSize = new Size(560, 372); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; Font = new Font("Segoe UI", 9.5f);
            state.SetBounds(16, 12, 528, 28); state.Font = new Font("Segoe UI", 13f, FontStyle.Bold); state.AutoEllipsis = true;
            info.SetBounds(16, 42, 528, 22); info.ForeColor = Color.DimGray; info.AutoEllipsis = true;
            log.SetBounds(16, 70, 528, 190); log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical; log.BackColor = Color.White;
            flash.SetBounds(16, 272, 140, 34); flash.Text = "Yazılım Yükle...";
            erase.SetBounds(164, 272, 120, 34); erase.Text = "Yazılımı Sil";
            bar.SetBounds(296, 280, 200, 18); bar.Maximum = 100; bar.Visible = false;
            pct.SetBounds(502, 280, 42, 18); pct.TextAlign = ContentAlignment.MiddleRight; pct.ForeColor = Color.DimGray; pct.Visible = false;
            flash.Click += (a, b) => Program.FlashClicked();
            erase.Click += (a, b) => Program.EraseClicked();
            open.SetBounds(16, 322, 120, 34); open.Text = "Tarayıcıda Aç";
            install.SetBounds(144, 322, 130, 34); install.Text = "Sürücüyü Kur";
            remove.SetBounds(282, 322, 170, 34); remove.Text = "Sürücüyü Kaldır ve Çık";
            close.SetBounds(460, 322, 84, 34); close.Text = "Kapat";
            open.Click += (a, b) => Program.OpenBrowserPublic();
            install.Click += (a, b) => Program.InstallClicked();
            remove.Click += (a, b) => Program.RemoveClicked();
            close.Click += (a, b) => Close();
            Controls.AddRange(new Control[] { state, info, log, flash, erase, bar, pct, open, install, remove, close });
            timer.Interval = 400; timer.Tick += (a, b) => Program.Tick(this); timer.Start();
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
body{font:15px Segoe UI,sans-serif;background:#eef0f2;display:flex;align-items:center;justify-content:center;min-height:90vh;margin:0}
.c{background:#fff;padding:28px 36px;border-radius:8px;border:1px solid #d3d7dc;max-width:520px}
button{font:600 15px Segoe UI,sans-serif;padding:10px 22px;border:0;border-radius:5px;background:#1d5fa7;color:#fff;cursor:pointer}
button:disabled{opacity:.5}.m{color:#5b636d}.b2{background:#f6f7f8;color:#1f2328;border:1px solid #b9c0c8}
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
$('erb').onclick=async()=>{if(!confirm('Karttaki yazılımın tamamı silinecek. Kart, yeniden yazılım yüklenene kadar çalışmaz. Silinsin mi?'))return;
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
        static bool drvAtStart, drvOurs, drvBusy;
        static string drvMsg = "";

        static Dictionary<string, object> DriverInfo()
        {
            return new Dictionary<string, object> { { "present", Driver.InStore() }, { "preexisting", drvAtStart }, { "ours", drvOurs },
                { "busy", drvBusy }, { "msg", drvMsg } };
        }

        static MainForm form;
        static volatile bool exitNow, closeRequested;
        static readonly List<string> pending = new List<string>();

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
            if (drvBusy) return;
            drvBusy = true;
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
                        if (rc == 0 && !Driver.InStore())
                        {
                            drvOurs = false; drvMsg = "Sürücü kaldırıldı. Uygulama kapanıyor.";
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
            if (!Driver.InStore() || drvBusy) return;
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
            if (MessageBox.Show(form, "Karttaki yazılımın tamamı silinecek (bütün flash).\n\nMotor dönüyorsa durur. Kart, yeniden yazılım yüklenene kadar çalışmaz. İşlem yaklaşık 15 saniye sürer; bitene kadar ST-Link kablosunu çıkarmayın.\n\nSilinsin mi?",
                    "BLDC ESC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string err = board.StartErase();
            if (err != null) MessageBox.Show(form, err, "BLDC ESC", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void Tick(MainForm f)
        {
            lock (pending) { foreach (var l in pending) f.AddLog(l); pending.Clear(); }
            bool busy = board.FlashBusy;
            f.SetFlash(busy, board.FlashPct);
            bool inStore = Driver.InStore();
            string e = board.Error, title, detail = null;
            Color c = Color.FromArgb(178, 38, 30);
            if (busy) { title = board.FlashKind; detail = board.FlashMsg; c = Color.FromArgb(29, 95, 167); }
            else if (e == "") { title = "Kart Bağlı"; c = Color.FromArgb(30, 122, 58); }
            else if (e.Contains("arayüzü taşıyan")) { title = "Kartta Yazılım Yok"; detail = "Yazılım Yükle düğmesiyle karta yazılım yükleyebilirsiniz."; c = Color.FromArgb(168, 100, 0); }
            else if (e.Contains("beklenen yazılım yok")) { title = "Tanınmayan Yazılım"; detail = "Karttaki yazılım bu uygulamayla çalışmıyor. Yazılım Yükle ile güncel yazılımı yükleyin."; c = Color.FromArgb(168, 100, 0); }
            else if (e.Contains("sürücüsü kurulu değil")) { title = "Sürücü Kurulu Değil"; detail = "ST-Link takılı. Bağlanmak için Sürücüyü Kur düğmesine basın."; c = Color.FromArgb(168, 100, 0); }
            else if (e.Contains("takılı değil")) { title = "ST-Link Takılı Değil"; detail = "ST-Link'i bilgisayara, SWD kablosunu karta takın; kart beslenmiş olsun."; c = Color.DimGray; }
            else if (e.Contains("bırakıldı")) { title = "ST-Link Başka Bir Araçta"; detail = "Birazdan kendiliğinden yeniden bağlanılacak."; c = Color.DimGray; }
            else if (e == "Bağlanılıyor" || e == board.FlashKind) { title = "Bağlanılıyor..."; c = Color.DimGray; }
            else { title = "Bağlantı Hatası"; detail = e; }
            f.SetState(title, c, detail ?? ("Adres: " + url),
                inStore && !drvBusy, !inStore && !drvBusy);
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
                if (closeRequested) continue;
                double idle = (DateTime.Now - board.PageSeen).TotalSeconds;
                bool bye = pageEver && DateTime.Now > byeAt && idle > 3, gone = pageEver && idle > 120;
                if (bye || gone)
                {
                    Log(bye ? "Tarayıcı sekmesi kapandı, uygulama kapanıyor." : "Sayfa 2 dakikadır açık değil, uygulama kapanıyor.");
                    closeRequested = true; pageEver = false; byeAt = DateTime.MaxValue;
                    CloseApp();
                }
            }
        }

        static bool Ping(int port)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/api/ping");
                req.Timeout = 800;
                using (var r = new StreamReader(req.GetResponse().GetResponseStream())) return r.ReadToEnd().Contains("bldc-esc");
            }
            catch { return false; }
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
                    string host = "", token = "", fname = "";
                    foreach (var l in lines)
                    {
                        if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(l.Substring(15).Trim(), out len);
                        else if (l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = l.Substring(5).Trim().ToLowerInvariant();
                        else if (l.StartsWith("X-ESC:", StringComparison.OrdinalIgnoreCase)) token = l.Substring(6).Trim();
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
                    Route(ns, method, path, req);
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

        static void Route(Stream ns, string method, string path, Dictionary<string, object> req)
        {
            if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                byte[] gz = board.UiGz;
                if (gz != null) Send(ns, 200, "text/html; charset=utf-8", gz, true);
                else Send(ns, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Waiting), false);
                return;
            }
            if (path == "/api/ping") { Json(ns, "bldc-esc"); return; }
            if (path == "/api/status")
            {
                pageEver = true; byeAt = DateTime.MaxValue;
                var s = board.Status(); s["ui"] = board.UiGz != null; s["driver"] = DriverInfo();
                Json(ns, s); return;
            }
            if (method != "POST") { Send(ns, 404, "application/json", Encoding.ASCII.GetBytes("{}"), false); return; }
            switch (path)
            {
                case "/api/cmd": board.SetCmd(Flag(req, "enabled", false), Num(req, "src", 1), Num(req, "value", 0)); Json(ns, board.Status()["control"]); return;
                case "/api/gains": board.GainsSet = new uint[] { (uint)Math.Max(0, Math.Min(500, Num(req, "kp", 50))), (uint)Math.Max(0, Math.Min(5000, Num(req, "ki", 333))) }; Json(ns, new object()); return;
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
