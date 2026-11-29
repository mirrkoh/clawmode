// Original implementation. Protocol references and license notes: README.txt.
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal sealed class Channel : IDisposable
{
    internal SafeFileHandle Handle;
    internal string Path;
    internal ushort Revision;
    [StructLayout(LayoutKind.Sequential)] struct Attributes { public int Size; public ushort Vendor,Product,Version; }
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle handle, ref Attributes attributes);
    [StructLayout(LayoutKind.Sequential)] internal struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] internal struct Caps {
        public ushort Usage, Page, Input, Output, Feature;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst=17)] public ushort[] Reserved;
        public ushort Links, InputButtons, InputValues, InputData, OutputButtons, OutputValues, OutputData, FeatureButtons, FeatureValues, FeatureData;
    }
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out Caps caps);
    [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, IntPtr caps, ref ushort count, IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FlushQueue(SafeFileHandle handle);
    [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError=true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);
    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, uint size, out uint needed, IntPtr device);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool ReadFile(SafeFileHandle handle, IntPtr buffer, int size, IntPtr count, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool WriteFile(SafeFileHandle handle, IntPtr buffer, int size, IntPtr count, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetOverlappedResult(SafeFileHandle handle, IntPtr overlapped, out uint count, bool wait);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);
    static Exception WinError() { return new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }

    static bool HasReport(IntPtr data, int type, ushort count, byte reportId) {
        if (count == 0) return false;
        IntPtr buffer = Marshal.AllocHGlobal(count * 72); // HIDP_VALUE_CAPS (Windows SDK)
        try {
            if (HidP_GetValueCaps(type, buffer, ref count, data) < 0) return false;
            for (int i=0; i<count; i++) if (Marshal.ReadByte(buffer, i*72+2)==reportId) return true;
            return false;
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    internal Channel() {
        Guid guid; HidD_GetHidGuid(out guid);
        IntPtr set=SetupDiGetClassDevs(ref guid,null,IntPtr.Zero,0x12);
        if (set == new IntPtr(-1)) throw WinError();
        try {
            for(uint index=0;;index++) {
                InterfaceData info=new InterfaceData(); info.Size=Marshal.SizeOf(info);
                if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,index,ref info)) {
                    if(Marshal.GetLastWin32Error()==259) break; throw WinError();
                }
                uint needed; SetupDiGetDeviceInterfaceDetail(set,ref info,IntPtr.Zero,0,out needed,IntPtr.Zero);
                IntPtr detail=Marshal.AllocHGlobal((int)needed);
                string path;
                try {
                    Marshal.WriteInt32(detail,IntPtr.Size==8?8:6);
                    if(!SetupDiGetDeviceInterfaceDetail(set,ref info,detail,needed,out needed,IntPtr.Zero)) throw WinError();
                    path=Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                } finally { Marshal.FreeHGlobal(detail); }
                string lower=path.ToLowerInvariant();
                if(!lower.Contains("vid_0db0&pid_1901&mi_01")) continue;
                SafeFileHandle handle=CreateFile(path,0xC0000000,3,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
                if(handle.IsInvalid) { handle.Dispose(); continue; }
                IntPtr data=IntPtr.Zero; bool valid=false;
                try {
                    Caps caps;
                    valid=HidD_GetPreparsedData(handle,out data) && HidP_GetCaps(data,out caps)>=0;
                    if(valid) {
                        HidP_GetCaps(data,out caps);
                        valid=caps.Page==0xFFA0 && caps.Usage==1 && caps.Input==64 && caps.Output==64
                            && HasReport(data,0,caps.InputValues,0x10) && HasReport(data,1,caps.OutputValues,0x0F);
                    }
                } finally { if(data!=IntPtr.Zero) HidD_FreePreparsedData(data); }
                if(!valid) { handle.Dispose(); continue; }
                Attributes attributes=new Attributes(); attributes.Size=Marshal.SizeOf(attributes);
                if(!HidD_GetAttributes(handle,ref attributes)) { handle.Dispose(); continue; }
                Handle=handle; Path=path; Revision=attributes.Version; return;
            }
        } finally { SetupDiDestroyDeviceInfoList(set); }
        throw new IOException("Interfaccia Claw 0DB0:1901 MI_01 / FFA0:0001 con report 10/0F non disponibile.");
    }
    bool Transfer(byte[] bytes, bool write, int timeout) {
        IntPtr buffer=Marshal.AllocHGlobal(bytes.Length);
        IntPtr ov=Marshal.AllocHGlobal(IntPtr.Size==8?32:20);
        using(EventWaitHandle done=new EventWaitHandle(false,EventResetMode.ManualReset)) {
            try {
                for(int i=0;i<(IntPtr.Size==8?32:20);i++) Marshal.WriteByte(ov,i,0);
                Marshal.WriteIntPtr(ov,IntPtr.Size==8?24:16,done.SafeWaitHandle.DangerousGetHandle());
                if(write) Marshal.Copy(bytes,0,buffer,bytes.Length);
                bool immediate=write?WriteFile(Handle,buffer,bytes.Length,IntPtr.Zero,ov):ReadFile(Handle,buffer,bytes.Length,IntPtr.Zero,ov);
                if(!immediate && Marshal.GetLastWin32Error()!=997) throw WinError();
                if(!immediate && !done.WaitOne(timeout)) {
                    CancelIoEx(Handle,ov); uint cancelled; GetOverlappedResult(Handle,ov,out cancelled,true);
                    return false;
                }
                uint count; if(!GetOverlappedResult(Handle,ov,out count,true)) throw WinError();
                if(count!=bytes.Length) throw new IOException("Report HID incompleto.");
                if(!write) Marshal.Copy(buffer,bytes,0,bytes.Length);
                return true;
            } finally { Marshal.FreeHGlobal(ov); Marshal.FreeHGlobal(buffer); }
        }
    }
    void Send(byte opcode, byte mode, byte keys) {
        // Only status query and controller-mode switch are permitted by this tool.
        if(opcode!=0x26 && opcode!=0x24) throw new InvalidOperationException();
        byte[] frame=new byte[64]; frame[0]=0x0F; frame[3]=0x3C; frame[4]=opcode;
        if(opcode==0x24) { frame[5]=mode; frame[6]=keys; }
        if(!Transfer(frame,true,2000)) throw new TimeoutException("Timeout invio HID.");
    }
    internal byte[] Query() {
        HidD_FlushQueue(Handle);
        Send(0x26,0,0);
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<2000) {
            byte[] frame=new byte[64];
            if(!Transfer(frame,false,250)) continue;
            if(frame[0]==0x10 && frame[1]==0 && frame[2]==0 && frame[3]==0x3C && frame[4]==0x27) return frame;
        }
        throw new TimeoutException("Nessuna risposta GamepadModeAck (27). Nessun cambio eseguito dalla lettura.");
    }
    internal byte[] Switch(byte mode, byte keys) {
        if(mode!=1 && mode!=4) throw new InvalidOperationException("Sono consentiti solo Gamepad e Desktop.");
        Send(0x24,mode,keys); Thread.Sleep(100);
        byte[] result=Query();
        if(result[5]!=mode || result[6]!=keys) throw new IOException("Cambio inviato, ma stato o funzione M1/M2 non confermati: "+BitConverter.ToString(result));
        return result;
    }
    internal byte[] ReadProfile(int offset,int length) {
        if(offset<0 || length<1 || offset+length>1478) throw new ArgumentOutOfRangeException();
        byte[] result=new byte[length];
        for(int done=0;done<length;) {
            int part=Math.Min(55,length-done), address=offset+done;
            HidD_FlushQueue(Handle);
            byte[] request=new byte[64]; request[0]=15; request[3]=60; request[4]=4;
            request[5]=0; request[6]=(byte)(address>>8); request[7]=(byte)address; request[8]=(byte)part;
            if(!Transfer(request,true,2000)) throw new TimeoutException("Timeout richiesta profilo RGB.");
            Stopwatch watch=Stopwatch.StartNew(); bool received=false;
            while(watch.ElapsedMilliseconds<2000) {
                byte[] frame=new byte[64]; if(!Transfer(frame,false,250)) continue;
                if(frame[0]!=16 || frame[1]!=0 || frame[2]!=0 || frame[3]!=60 || frame[4]!=5) continue;
                if(frame[6]*256+frame[7]!=address || frame[8]!=part) continue;
                Array.Copy(frame,9,result,done,part); received=true; break;
            }
            if(!received) throw new IOException("Risposta profilo mancante/non valida a offset "+address);
            done+=part;
        }
        return result;
    }
    internal void WriteLightFrame(int offset,byte[] bytes) {
        if(Revision!=0x0230 || bytes.Length!=31 || (offset!=587 && offset!=807 && offset!=1027 && offset!=1247)
            || bytes[0]<1 || bytes[0]>8 || bytes[1]!=9 || bytes[2]>20 || bytes[3]>100)
            throw new IOException("Scrittura RGB rifiutata: firmware/layout non validato.");
        byte[] frame=new byte[64]; frame[0]=15; frame[3]=60; frame[4]=0x21;
        frame[5]=1; frame[6]=(byte)(offset>>8); frame[7]=(byte)offset; frame[8]=31;
        Array.Copy(bytes,0,frame,9,31);
        if(!Transfer(frame,true,2000)) throw new IOException("Timeout scrittura RGB RAM; verificare lo stato.");
        Thread.Sleep(40);
        if(!Led.Equal(bytes,ReadProfile(offset,31))) throw new IOException("Verifica RGB RAM fallita.");
    }
    public void Dispose() { if(Handle!=null) Handle.Dispose(); }
}

internal static class Led {
    static byte[] original,lastWritten;
    static string device;
    static int offset;
    static byte animationIndex;
    internal static bool Equal(byte[] a,byte[] b) {
        if(a==null || b==null || a.Length!=b.Length) return false;
        for(int i=0;i<a.Length;i++) if(a[i]!=b[i]) return false; return true;
    }
    internal static int Offset { get { return offset; } }
    static byte[] ColorFrame(byte mode) {
        byte[] target=(byte[])original.Clone(); target[0]=1;
        for(int i=0;i<9;i++) { target[4+i*3]=0; target[5+i*3]=(byte)(mode==1?255:0); target[6+i*3]=(byte)(mode==4?255:0); }
        return target;
    }
    static bool Recognized(byte[] bytes) {
        // The CLI may have set the other indicator color between tray operations.
        return Equal(bytes,lastWritten) || Equal(bytes,ColorFrame(1)) || Equal(bytes,ColorFrame(4));
    }
    static void Prepare(Channel channel) {
        if(channel.Revision!=0x0230) throw new IOException("LED disabilitati: firmware diverso da 2.30.");
        if(original!=null) { if(device!=channel.Path) throw new IOException("Identita controller cambiata: LED non aggiornati."); return; }
        byte[] full=channel.ReadProfile(0,1478);
        if(full[586]>3 || full[1467]!=0) throw new IOException("Profilo RGB non gestito (animazione/audio).");
        int start=587+full[586]*220;
        if(full[start]<1 || full[start]>8 || full[start+1]!=9 || full[start+2]>20 || full[start+3]>100)
            throw new IOException("Profilo RGB non valido: nessuna scrittura LED.");
        byte[] backup=new byte[31]; Array.Copy(full,start,backup,0,31);
        // Persist only a local backup file, never the controller's ROM.
        File.WriteAllBytes(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"led-backup-"+Process.GetCurrentProcess().Id+".bin"),full);
        original=backup; lastWritten=(byte[])backup.Clone(); offset=start; animationIndex=full[586]; device=channel.Path;
    }
    internal static string Apply(Channel channel,byte mode) {
        if(mode!=1 && mode!=4) throw new IOException("Modalita sconosciuta: LED non aggiornati.");
        Prepare(channel);
        if(channel.ReadProfile(586,1)[0]!=animationIndex || channel.ReadProfile(1467,1)[0]!=0)
            throw new IOException("Animazione/audio modificati: LED non aggiornati.");
        byte[] current=channel.ReadProfile(offset,31);
        if(!Recognized(current)) throw new IOException("RGB diverso dagli indicatori gestiti: nessuna sovrascrittura.");
        byte[] target=ColorFrame(mode);
        if(!Equal(current,target)) {
            lastWritten=(byte[])target.Clone(); // Also permits recovery after an uncertain write result.
            channel.WriteLightFrame(offset,target);
        }
        return "LED "+(mode==1?"verde":"blu")+" RAM verificato; luminosita="+target[3]+"%";
    }
    internal static string TryApply(Channel channel,byte mode) {
        try { return Apply(channel,mode); }
        catch(Exception ex) { return "AVVISO LED: "+ex.Message; }
    }
    internal static string Restore(Channel channel) {
        if(original==null) return "Nessuna modifica LED da ripristinare.";
        if(channel.Path!=device || channel.Revision!=0x0230) throw new IOException("Ripristino LED rifiutato: dispositivo cambiato.");
        if(channel.ReadProfile(586,1)[0]!=animationIndex || channel.ReadProfile(1467,1)[0]!=0)
            throw new IOException("Animazione/audio esterni rilevati: ripristino non eseguito.");
        byte[] current=channel.ReadProfile(offset,31);
        if(Equal(current,original)) { lastWritten=(byte[])original.Clone(); return "LED originali gia presenti."; }
        if(!Recognized(current)) throw new IOException("RGB esterno rilevato: ripristino non eseguito.");
        channel.WriteLightFrame(offset,original); lastWritten=(byte[])original.Clone();
        return "LED originali ripristinati e verificati in RAM.";
    }
    internal static string RestoreSession() {
        using(Mutex mutex=new Mutex(false,"Local\\MinimalClawMode-A2VM")) {
            if(!mutex.WaitOne(6000)) return "AVVISO LED: controller occupato, ripristino non eseguito.";
            try { if(original==null) return "Nessuna modifica LED."; using(Channel channel=new Channel()) return Restore(channel); }
            catch(Exception ex) { return "AVVISO LED: "+ex.Message; }
            finally { mutex.ReleaseMutex(); }
        }
    }
    internal static void CheckOtherBytes(byte[] baseline,byte[] actual) {
        for(int i=0;i<baseline.Length;i++) if((i<offset || i>=offset+31) && baseline[i]!=actual[i])
            throw new IOException("Profilo diverso fuori dal frame LED: offset "+i);
    }
}

internal static class Program {
    static string Name(byte mode) { return mode==1?"Gamepad":mode==4?"Desktop":"Altro ("+mode+")"; }
    static string LogPath { get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"last-result.txt"); } }
    static void Output(string message) { Console.WriteLine(message); File.WriteAllText(LogPath,DateTime.Now.ToString("s")+" "+message+Environment.NewLine,Encoding.UTF8); }
    [STAThread]
    internal static int Main(string[] args) {
#if TRAY_BUILD
        if(args.Length==0) return Tray.Run();
#endif
        string action=args.Length==0?"status":args[0].ToLowerInvariant();
        if(args.Length==1 && action=="stop") {
            try { using(EventWaitHandle signal=EventWaitHandle.OpenExisting("Local\\MinimalClawMode-Stop")) signal.Set(); Console.WriteLine("Uscita tray richiesta, con ripristino LED."); return 0; }
            catch(WaitHandleCannotBeOpenedException) { Console.WriteLine("Tray non attiva."); return 0; }
        }
        if(args.Length>1 || (action!="status" && action!="inspect" && action!="toggle" && action!="gamepad" && action!="desktop" && action!="selftest" && action!="led-inspect" && action!="led-sync" && action!="led-selftest")) {
            Console.WriteLine("ClawMode status | inspect | toggle | gamepad | desktop | selftest | led-inspect | led-sync | led-selftest"); return 2;
        }
        using(Mutex mutex=new Mutex(false,"Local\\MinimalClawMode-A2VM")) {
            if(!mutex.WaitOne(0)) { Console.WriteLine("Un altro cambio e' in corso."); return 3; }
            try {
                string board=Convert.ToString(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS","BaseBoardProduct", ""));
                if(!String.Equals(board,"MS-1T52",StringComparison.OrdinalIgnoreCase)) throw new IOException("Strumento verificato solo per MSI Claw A2VM MS-1T52; dispositivo escluso: "+board);
                using(Channel channel=new Channel()) {
                    byte[] initial=channel.Query(); byte mode=initial[5], keys=initial[6];
                    if(action=="led-inspect") {
                        byte[] profile=channel.ReadProfile(0,1478);
                        File.WriteAllBytes(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"led-read-profile.bin"),profile);
                        int animation=profile[586], start=587+animation*220;
                        Output("Revision="+channel.Revision.ToString("X4")+"; animation="+animation+"; bytes="+BitConverter.ToString(profile,586,32)+"; audio="+profile[1467]); return 0;
                    }
                    if(action=="inspect") { Output(channel.Path+Environment.NewLine+BitConverter.ToString(initial)); return 0; }
                    if(action=="status") { Output(Name(mode)+"; M1/M2="+keys); return 0; }
                    if(action=="led-sync") { Output(Name(mode)+"; "+Led.TryApply(channel,mode)); return 0; }
                    if(mode!=1 && mode!=4) throw new IOException("Modalita iniziale non gestita; nessun cambio eseguito.");
                    if(keys>1) throw new IOException("Funzione M1/M2 sconosciuta; nessun cambio eseguito.");
                    byte target=action=="gamepad"?(byte)1:action=="desktop"?(byte)4:mode==1?(byte)4:(byte)1;
                    if(action=="led-selftest") {
                        byte[] baseline=channel.ReadProfile(0,1478);
                        string result="";
                        try {
                            Led.Apply(channel,mode);
                            channel.Switch(target,keys); result=Led.Apply(channel,target);
                            Led.CheckOtherBytes(baseline,channel.ReadProfile(0,1478));
                            channel.Switch(mode,keys); result+="; "+Led.Apply(channel,mode);
                            Led.CheckOtherBytes(baseline,channel.ReadProfile(0,1478));
                        } finally { try { channel.Switch(mode,keys); } finally { Led.Restore(channel); } }
                        if(!Led.Equal(baseline,channel.ReadProfile(0,1478))) throw new IOException("Ripristino del profilo originale non confermato.");
                        Output("TEST OK: "+Name(mode)+" -> "+Name(target)+" -> "+Name(mode)+"; "+result+"; tutti i 1478 byte originali ripristinati."); return 0;
                    }
                    if(action=="selftest") {
                        string result="";
                        try { channel.Switch(target,keys); result=Name(mode)+" -> "+Name(target)+" verificato; "+Led.TryApply(channel,target); }
                        finally { channel.Switch(mode,keys); result+="; "+Led.TryApply(channel,mode); }
                        Output(result+"; ripristino "+Name(mode)+" verificato; M1/M2="+keys); return 0;
                    }
                    if(target!=mode) channel.Switch(target,keys);
                    Output(Name(mode)+" -> "+Name(target)+"; M1/M2="+keys+"; "+Led.TryApply(channel,target)); return 0;
                }
            } catch(Exception ex) { Output("ERRORE: "+ex.Message); return 1; }
            finally { mutex.ReleaseMutex(); }
        }
    }
}

#if TRAY_BUILD
internal sealed class Tray : System.Windows.Forms.NativeWindow, IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct RawDevice { public ushort Page,Usage; public uint Flags; public IntPtr Window; }
    [DllImport("user32.dll", SetLastError=true)] static extern bool RegisterRawInputDevices(RawDevice[] devices,uint count,uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr raw,uint command,IntPtr buffer,ref uint size,uint headerSize);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr device,uint command,StringBuilder name,ref uint size);
    readonly System.Windows.Forms.NotifyIcon icon;
    readonly System.Windows.Forms.ContextMenuStrip menu;
    TouchSwitch touch;
    bool physicalDown;
    long lastPhysical=-10000;
    readonly Stopwatch clock=Stopwatch.StartNew();
    static void PhysicalLog(string message) { File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"physical-button.txt"),DateTime.Now.ToString("o")+" "+message+Environment.NewLine); }
    bool busy;
    bool ledWarningShown;
    System.Threading.Tasks.Task running;
    EventWaitHandle stopSignal;
    RegisteredWaitHandle stopWait;
    Tray() {
        CreateHandle(new System.Windows.Forms.CreateParams { Caption="ClawMode physical button", Parent=new IntPtr(-3) });
        stopSignal=new EventWaitHandle(false,EventResetMode.AutoReset,"Local\\MinimalClawMode-Stop"); stopSignal.Reset();
        stopWait=ThreadPool.RegisterWaitForSingleObject(stopSignal,delegate { PostMessage(Handle,0x10,IntPtr.Zero,IntPtr.Zero); },null,Timeout.Infinite,true);
        icon=new System.Windows.Forms.NotifyIcon { Icon=System.Drawing.SystemIcons.Application, Text="ClawMode — pulsante MSI", Visible=true };
        menu=new System.Windows.Forms.ContextMenuStrip();
        Add("Cambia Gamepad / Desktop", "toggle"); Add("Gamepad", "gamepad"); Add("Desktop", "desktop"); Add("Leggi stato", "status");
        menu.Items.Add("Esci",null,delegate { System.Windows.Forms.Application.ExitThread(); });
        menu.Items.Insert(menu.Items.Count-1,new System.Windows.Forms.ToolStripMenuItem("Mostra/nascondi pulsante touch",null,delegate { if(touch.Visible) touch.Hide(); else touch.Show(); }));
        icon.ContextMenuStrip=menu;
        icon.DoubleClick+=delegate { Execute("toggle"); };
        touch=new TouchSwitch(delegate { Execute("toggle"); });
        RawDevice device=new RawDevice { Page=1,Usage=6,Flags=0x100,Window=Handle };
        if(!RegisterRawInputDevices(new RawDevice[]{device},1,(uint)Marshal.SizeOf(device))) {
            touch.Show();
            icon.ShowBalloonTip(4000,"ClawMode","Ascolto del pulsante non disponibile. E' attivo il pulsante touch.",System.Windows.Forms.ToolTipIcon.Warning);
            PhysicalLog("RAW subscription failed: "+Marshal.GetLastWin32Error());
        } else {
            PhysicalLog("READY: ACPI MSNB1001, E0:39 / VK FF; toggle su rilascio; debounce 1000 ms");
        }
        Execute("led-sync");
    }
    void ReadPhysicalButton(IntPtr input) {
        uint header=(uint)(IntPtr.Size==8?24:16),size=0;
        if(GetRawInputData(input,0x10000003,IntPtr.Zero,ref size,header)!=0 || size<header+16) return;
        IntPtr raw=Marshal.AllocHGlobal((int)size);
        try {
            if(GetRawInputData(input,0x10000003,raw,ref size,header)!=size || Marshal.ReadInt32(raw)!=1) return;
            int offset=(int)header;
            ushort scan=(ushort)Marshal.ReadInt16(raw,offset), flags=(ushort)Marshal.ReadInt16(raw,offset+2), key=(ushort)Marshal.ReadInt16(raw,offset+6);
            if(scan!=0x39 || key!=0xFF || (flags & 6)!=2) return;
            uint nameSize=1024; StringBuilder name=new StringBuilder(1024);
            if(GetRawInputDeviceInfo(Marshal.ReadIntPtr(raw,8),0x20000007,name,ref nameSize)==uint.MaxValue) return;
            if(!name.ToString().StartsWith(@"\\?\ACPI#MSNB1001#",StringComparison.OrdinalIgnoreCase)) return;
            if((flags&1)==0) { physicalDown=true; return; }
            if(!physicalDown) return;
            physicalDown=false;
            long now=clock.ElapsedMilliseconds;
            if(now-lastPhysical<1000 || busy) { PhysicalLog("pulsazione ignorata (debounce/operazione in corso)"); return; }
            lastPhysical=now; PhysicalLog("MSI release -> toggle"); Execute("toggle");
        } finally { Marshal.FreeHGlobal(raw); }
    }
    void Add(string label,string command) { menu.Items.Add(label,null,delegate { Execute(command); }); }
    void Execute(string command) {
        if(busy) return; busy=true;
        running=System.Threading.Tasks.Task.Run(delegate {
            try {
                pendingCode=Program.Main(new string[] {command});
                pendingMessage=File.ReadAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"last-result.txt"));
            } catch(Exception ex) { pendingCode=1; pendingMessage=ex.Message; }
            // NotifyIcon updates are marshalled through the UI message loop.
            PostMessage(Handle,0x8001,IntPtr.Zero,IntPtr.Zero);
        });
    }
    string pendingMessage; int pendingCode;
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,uint msg,IntPtr w,IntPtr l);
    protected override void WndProc(ref System.Windows.Forms.Message msg) {
        if(msg.Msg==0x00FF) ReadPhysicalButton(msg.LParam);
        else if(msg.Msg==0x0010) System.Windows.Forms.Application.ExitThread();
        else if(msg.Msg==0x8001) {
            busy=false;
            PhysicalLog("RESULT "+pendingMessage.Trim());
            icon.Text=pendingCode==0?"ClawMode — "+(pendingMessage.Contains("-> Desktop") || pendingMessage.Contains(" Desktop;")?"Desktop":"Gamepad / stato letto"):"ClawMode — errore, vedi last-result.txt";
            if(pendingCode!=0) icon.ShowBalloonTip(5000,"ClawMode",pendingMessage,System.Windows.Forms.ToolTipIcon.Error);
            else if(pendingMessage.Contains("AVVISO LED") && !ledWarningShown) {
                ledWarningShown=true; icon.ShowBalloonTip(5000,"ClawMode — modalità cambiata, LED non confermato",pendingMessage,System.Windows.Forms.ToolTipIcon.Warning);
            }
            else if(pendingMessage.IndexOf(" -> ",StringComparison.Ordinal)<0 && !pendingMessage.Contains("LED")) icon.ShowBalloonTip(3000,"ClawMode",pendingMessage,System.Windows.Forms.ToolTipIcon.Info);
        }
        base.WndProc(ref msg);
    }
    public void Dispose() {
        if(stopWait!=null) stopWait.Unregister(null);
        if(running!=null) running.Wait();
        PhysicalLog("EXIT "+Led.RestoreSession());
        if(stopSignal!=null) stopSignal.Dispose();
        RawDevice device=new RawDevice { Page=1,Usage=6,Flags=1,Window=IntPtr.Zero };
        RegisterRawInputDevices(new RawDevice[]{device},1,(uint)Marshal.SizeOf(device));
        if(touch!=null) touch.Dispose(); icon.Visible=false; icon.Dispose(); menu.Dispose(); DestroyHandle();
    }
    internal static int Run() {
        using(Mutex singleton=new Mutex(false,"Local\\MinimalClawMode-Tray")) {
            if(!singleton.WaitOne(0)) return 3;
            try { System.Windows.Forms.Application.EnableVisualStyles(); using(Tray tray=new Tray()) System.Windows.Forms.Application.Run(); return 0; }
            finally { singleton.ReleaseMutex(); }
        }
    }
}

internal sealed class TouchSwitch : System.Windows.Forms.Form {
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override System.Windows.Forms.CreateParams CreateParams {
        get { var value=base.CreateParams; value.ExStyle|=0x08000080; return value; }
    }
    internal TouchSwitch(Action toggle) {
        Text="ClawMode touch"; FormBorderStyle=System.Windows.Forms.FormBorderStyle.None;
        ShowInTaskbar=false; TopMost=true; StartPosition=System.Windows.Forms.FormStartPosition.Manual;
        Size=new System.Drawing.Size(170,48);
        var area=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
        Location=new System.Drawing.Point(area.Right-Width-12,area.Bottom-Height-12);
        var button=new System.Windows.Forms.Button { Text="Cambia modalità",Dock=System.Windows.Forms.DockStyle.Fill,
            BackColor=System.Drawing.Color.FromArgb(32,40,48),ForeColor=System.Drawing.Color.White,
            FlatStyle=System.Windows.Forms.FlatStyle.Flat,TabStop=false };
        button.Click+=delegate { toggle(); }; Controls.Add(button);
    }
    protected override void WndProc(ref System.Windows.Forms.Message message) {
        if(message.Msg==0x21) { message.Result=new IntPtr(3); return; } // MA_NOACTIVATE
        base.WndProc(ref message);
    }
}
#endif
