using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;


internal sealed class LocalProxy {
    public readonly IPAddress Address;
    public readonly int Port;
    public LocalProxy(IPAddress address, int port) {
        if (!IPAddress.IsLoopback(address) || port < 1 || port > 65535)
            throw new ArgumentException("请选择本机 1 到 65535 之间的端口。");
        Address=address; Port=port;
    }
    public string Url { get { return new UriBuilder("http",Address.ToString(),Port).Uri.GetLeftPart(UriPartial.Authority); } }
    public override string ToString() { return new IPEndPoint(Address,Port).ToString(); }

    public static LocalProxy Parse(string value) {
        string address=value.Trim();
        if(address.IndexOf("://",StringComparison.Ordinal)<0) address="http://"+address;
        Uri u;
        if(!Uri.TryCreate(address,UriKind.Absolute,out u) || u.Scheme!="http" || u.UserInfo.Length!=0 ||
           u.Query.Length!=0 || u.Fragment.Length!=0 || u.AbsolutePath!="/")
            throw new Exception("系统代理不是普通 HTTP 或混合代理。请切换到手动端口。");
        string host=u.Host.Trim('[',']');
        IPAddress ip;
        if(host.Equals("localhost",StringComparison.OrdinalIgnoreCase)) ip=IPAddress.Loopback;
        else if(!IPAddress.TryParse(host,out ip) || !IPAddress.IsLoopback(ip))
            throw new Exception("系统代理不在本机回环地址。请选择本地代理的手动端口。");
        return new LocalProxy(ip,u.Port);
    }
    public static LocalProxy FromSetting(string setting) {
        string generic=null,http=null,https=null;
        foreach(string raw in setting.Split(new[]{';',' ','\t'},StringSplitOptions.RemoveEmptyEntries)) {
            int pos=raw.IndexOf('=');
            if(pos<0) generic=raw;
            else {
                string key=raw.Substring(0,pos).ToLowerInvariant();
                if(key=="https") https=raw.Substring(pos+1);
                if(key=="http") http=raw.Substring(pos+1);
            }
        }
        string value=https??generic??http;
        if(String.IsNullOrWhiteSpace(value)) throw new Exception("系统没有可用的 HTTP 代理端口，请切换到手动端口。");
        return Parse(value);
    }
    public static LocalProxy Detect() {
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")) {
            if(key==null) throw new Exception("找不到当前用户的系统代理设置。");
            if(!String.IsNullOrWhiteSpace(Convert.ToString(key.GetValue("AutoConfigURL")))) {
                var target=new Uri("https://api.openai.com/");
                var proxy=WebRequest.GetSystemWebProxy().GetProxy(target);
                if(proxy==null || proxy==target) throw new Exception("自动配置为 OpenAI 选择了直连，请切换到手动端口。");
                return Parse(proxy.AbsoluteUri);
            }
            if(Convert.ToInt32(key.GetValue("ProxyEnable",0))!=1)
                throw new Exception("Windows 未启用固定代理。请开启系统代理，或切换到手动端口。");
            return FromSetting(Convert.ToString(key.GetValue("ProxyServer")));
        }
    }
}

internal static class ProxyApp {
    public static string FindApp() {
        string script = "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);$ErrorActionPreference='Stop';" +
            "$p=Get-AppxPackage -Name 'OpenAI.Codex' | Select-Object -First 1;if (!$p) {exit 2};" +
            "$a=(Get-AppxPackageManifest $p).Package.Applications.Application | Where-Object {$_.Id -eq 'App'} | Select-Object -First 1;" +
            "if (!$a) {exit 3};[Console]::Write([IO.Path]::Combine($p.InstallLocation,[string]$a.Executable))";
        string ps=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        var s=new ProcessStartInfo(ps,"-NoProfile -NonInteractive -Command \""+script+"\"");
        s.UseShellExecute=false; s.CreateNoWindow=true; s.RedirectStandardOutput=true; s.RedirectStandardError=true;
        s.StandardOutputEncoding=Encoding.UTF8;
        using(var p=Process.Start(s)) {
            var stdout=p.StandardOutput.ReadToEndAsync(); var stderr=p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) {try {p.Kill();} catch {} throw new Exception("读取应用清单超时。");}
            Task.WaitAll(stdout,stderr); string path=stdout.Result.Trim();
            if(p.ExitCode!=0 || !File.Exists(path) || !String.Equals(Path.GetFileName(path),"ChatGPT.exe",StringComparison.OrdinalIgnoreCase))
                throw new Exception("未找到支持的 Microsoft Store 版 ChatGPT，请确认当前用户已安装。");
            if(!File.Exists(Path.Combine(Path.GetDirectoryName(path),"chrome_elf.dll")))
                throw new Exception("此版 ChatGPT 不符合已验证的 Chromium 启动方式。");
            return Path.GetFullPath(path);
        }
    }
    public static ProcessStartInfo StartInfo(string app,LocalProxy proxy) {
        string Proxy=proxy.Url;
        var s=new ProcessStartInfo(app,"--proxy-server="+Proxy);
        s.WorkingDirectory=Path.GetDirectoryName(app); s.UseShellExecute=false;
        foreach(string key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY"}) s.EnvironmentVariables[key]=Proxy;
        s.EnvironmentVariables["NO_PROXY"]="localhost,127.0.0.1,::1";
        s.EnvironmentVariables["NODE_USE_ENV_PROXY"]="1";
        return s;
    }
    public static void Probe(LocalProxy proxy) {
        using(var c=new TcpClient(proxy.Address.AddressFamily)) {
            if(!c.ConnectAsync(proxy.Address,proxy.Port).Wait(3000)) throw new Exception("连接 "+proxy+" 超时。");
            c.SendTimeout=2500; c.ReceiveTimeout=4000;
            using(var n=c.GetStream()) {
                byte[] req=Encoding.ASCII.GetBytes("CONNECT api.openai.com:443 HTTP/1.1\r\nHost: api.openai.com:443\r\n\r\n");
                n.Write(req,0,req.Length);
                var line=new StringBuilder();
                while(line.Length<256) { int b=n.ReadByte(); if(b<0 || b==10) break; if(b!=13) line.Append((char)b); }
                string[] parts=line.ToString().Split(' ');
                if(parts.Length<2 || !parts[0].StartsWith("HTTP/") || parts[1]!="200")
                    throw new Exception(proxy+" 未接受 HTTPS 隧道请求，请检查 HTTP 或混合端口。");
            }
        }
    }
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool order,int family,int tableClass,uint reserved);
    public static HashSet<int> ProxyClients(LocalProxy proxy) {
        bool v6=proxy.Address.AddressFamily==AddressFamily.InterNetworkV6;
        int family=v6?23:2; byte[] address=proxy.Address.GetAddressBytes();
        int size=0;
        if(GetExtendedTcpTable(IntPtr.Zero,ref size,false,family,5,0)!=122 || size<4) throw new Exception("无法读取 TCP 连接表。");
        for(int attempt=0;attempt<3;attempt++) {
            IntPtr table=Marshal.AllocHGlobal(size);
            try {
                uint rc=GetExtendedTcpTable(table,ref size,false,family,5,0);
                if(rc==122) continue;
                if(rc!=0) throw new Exception("无法读取 TCP 连接表。");
                var ids=new HashSet<int>(); int count=Marshal.ReadInt32(table);
                for(int i=0;i<count;i++) { int row=4+(v6?56:24)*i;
                    int addr=row+(v6?24:12), port=row+(v6?44:16);
                    if(Marshal.ReadInt32(table,row+(v6?48:0))!=5 ||
                        ((Marshal.ReadByte(table,port)<<8)|Marshal.ReadByte(table,port+1))!=proxy.Port) continue;
                    bool match=true;
                    for(int j=0;j<address.Length;j++) if(Marshal.ReadByte(table,addr+j)!=address[j]) {match=false;break;}
                    if(match) ids.Add(Marshal.ReadInt32(table,row+(v6?52:20)));
                }
                return ids;
            } finally { Marshal.FreeHGlobal(table); }
        }
        throw new Exception("连接表正在变化，请重试。");
    }
    public static string Observed(string app,LocalProxy proxy) {
        string root=Path.GetDirectoryName(app)+Path.DirectorySeparatorChar;
        foreach(int id in ProxyClients(proxy)) {
            try {using(var p=Process.GetProcessById(id)) {
                string path=p.MainModule.FileName;
                if(path.StartsWith(root,StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(path)+"  ·  PID "+id;
            }} catch(InvalidOperationException){} catch(ArgumentException){} catch(System.ComponentModel.Win32Exception){}
        }
        return null;
    }
    // Pin each matching process before checking its image path and sending a close request.
    static int VisitInstances(string app, Action<Process> visit) {
        string name=Path.GetFileNameWithoutExtension(app);
        var list=Process.GetProcessesByName(name);
        int count=0;
        try {
            using(var self=Process.GetCurrentProcess()) {
                foreach(var p in list) {
                    try {
                        if(p.SessionId!=self.SessionId) continue;
                        var pinned=p.SafeHandle;
                        if(p.HasExited || !String.Equals(p.MainModule.FileName,app,StringComparison.OrdinalIgnoreCase)) continue;
                        count++;
                        if(visit!=null) visit(p);
                    } catch(InvalidOperationException) { if(!p.HasExited) throw; }
                      catch(System.ComponentModel.Win32Exception) { if(!p.HasExited) throw; }
                }
            }
        } finally { foreach(var p in list) p.Dispose(); }
        return count;
    }
    public static bool IsOpen(string app) { return VisitInstances(app,null)>0; }
    public static async Task<bool> CloseAndWait(string app, bool force) {
        VisitInstances(app,delegate(Process p) {
            if(force) p.Kill();
            else if(p.MainWindowHandle!=IntPtr.Zero) p.CloseMainWindow();
        });
        var timer=Stopwatch.StartNew();
        while(IsOpen(app)) {
            if(timer.ElapsedMilliseconds>=8000) return false;
            await Task.Delay(250);
        }
        return true;
    }
}


internal sealed class MainWindow : Form {
    readonly RadioButton automatic=new RadioButton {Text="自动读取系统代理",AutoSize=true};
    readonly RadioButton manual=new RadioButton {Text="手动端口",AutoSize=true};
    readonly NumericUpDown port=new NumericUpDown {Minimum=1,Maximum=65535,Value=7890,Width=82};
    readonly Timer monitor=new Timer();
    readonly Label target,connection,observed,message;
    readonly Button start,restart,test;
    string app; bool checking; LocalProxy selected;
    static string PrefPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ChatGPTProxyLauncher","port.txt");}}
    void LoadPreferences() {
        automatic.Checked=true;
        try {
            var fields=File.ReadAllLines(PrefPath); int n;
            if(fields.Length==2 && Int32.TryParse(fields[1],out n) && n>=1 && n<=65535) {
                port.Value=n; if(fields[0]=="manual") manual.Checked=true;
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
    }
    void SavePreferences() {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(PrefPath));
            File.WriteAllLines(PrefPath,new[]{manual.Checked?"manual":"auto",port.Value.ToString()});
        } catch(IOException){} catch(UnauthorizedAccessException){}
    }
    public MainWindow() {
        Text="ChatGPT 代理启动器"; Font=new Font("Microsoft YaHei UI",10);
        BackColor=Color.FromArgb(245,248,252); StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(625,405); MinimumSize=new Size(620,440); AutoScaleMode=AutoScaleMode.Dpi;
        var grid=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(22,16,22,16) };
        foreach(int height in new[]{46,39,39,40,42,57,63}) grid.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,100)); Controls.Add(grid);
        var title=Line("ChatGPT 代理启动器"); title.Font=new Font(Font.FontFamily,17,FontStyle.Bold); grid.Controls.Add(title);
        var modes=new FlowLayoutPanel {Dock=DockStyle.Fill,WrapContents=false};
        automatic.Margin=new Padding(0,5,22,0); manual.Margin=new Padding(0,5,8,0);
        port.AccessibleName="手动代理端口"; modes.Controls.Add(automatic); modes.Controls.Add(manual); modes.Controls.Add(port);
        grid.Controls.Add(modes); LoadPreferences();
        target=Line(""); grid.Controls.Add(target); connection=Line(""); grid.Controls.Add(connection);
        observed=Line(""); grid.Controls.Add(observed);
        var actions=new FlowLayoutPanel {Dock=DockStyle.Fill,WrapContents=false,Padding=new Padding(0,5,0,0)};
        start=ButtonFor("用代理启动 ChatGPT",180); start.BackColor=Color.FromArgb(29,78,143); start.ForeColor=Color.White;
        restart=ButtonFor("重启 ChatGPT",138); test=ButtonFor("重新检测",112);
        actions.Controls.Add(start); actions.Controls.Add(restart); actions.Controls.Add(test); grid.Controls.Add(actions);
        message=Line(""); grid.Controls.Add(message);
        var foot=Line("端口更改会在下次启动 ChatGPT 时生效。"); foot.ForeColor=Color.DimGray; grid.Controls.Add(foot);
        ResetTarget();
        automatic.CheckedChanged+=async delegate {if(automatic.Checked) {ResetTarget(); await Check(LauncherAction.Check);}};
        manual.CheckedChanged+=delegate {if(manual.Checked) ResetTarget();};
        port.ValueChanged+=delegate {if(manual.Checked) ResetTarget();};
        start.Click+=async delegate {await Check(LauncherAction.Start);}; restart.Click+=async delegate {await Check(LauncherAction.Restart);};
        test.Click+=async delegate {await Check(LauncherAction.Check);};
        Shown+=async delegate {await Check(LauncherAction.Check); if(!IsDisposed) monitor.Start();};
        monitor.Interval=1000; monitor.Tick+=delegate {
            if(app==null || checking || selected==null) return;
            try {string who=ProxyApp.Observed(app,selected); if(who!=null)
                observed.Text="最近观察到　"+who+" → "+selected.Port+"　"+DateTime.Now.ToString("HH:mm:ss");
            } catch(Exception e){observed.Text="连接记录　"+e.GetBaseException().Message;}
        };
        FormClosed+=delegate {monitor.Dispose(); SavePreferences();};
    }
    void ResetTarget() {
        port.Enabled=manual.Checked && !checking;
        selected=manual.Checked?new LocalProxy(IPAddress.Loopback,(int)port.Value):null;
        target.Text=selected==null?"系统代理　等待读取":"手动代理　"+selected;
        connection.Text="代理检测　尚未检测"; observed.Text="连接记录　尚未观察到连接";
        message.Text="可点击“重新检测”测试当前端口。";
    }
    Label Line(string s) {return new Label {Text=s,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};}
    Button ButtonFor(string s,int w) {return new Button {Text=s,Width=w,Height=38,FlatStyle=FlatStyle.Flat,Margin=new Padding(0,0,12,0)};}
    enum LauncherAction { Check, Start, Restart }
    async Task<bool> QuitForRestart(string appPath) {
        message.Text="正在请求 ChatGPT 正常退出…";
        if(await ProxyApp.CloseAndWait(appPath,false)) return true;
        if(IsDisposed) return false;
        var choice=MessageBox.Show(this,
            "ChatGPT 仍在运行，可能已缩到托盘。强制关闭可能丢失未保存的内容。要强制关闭并重新启动吗？",
            "重启 ChatGPT",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2);
        if(choice!=DialogResult.Yes) {message.Text="已取消重启。可从系统托盘退出 ChatGPT 后再试。"; return false;}
        message.Text="正在等待 ChatGPT 进程结束…";
        if(!await ProxyApp.CloseAndWait(appPath,true))
            throw new Exception("ChatGPT 仍未完全退出，请从系统托盘退出后重试。");
        return true;
    }
    async Task Check(LauncherAction action) {
        if(checking) return;
        checking=true; automatic.Enabled=manual.Enabled=port.Enabled=start.Enabled=restart.Enabled=test.Enabled=false;
        try {
            selected=null; observed.Text="连接记录　尚未观察到连接";
            connection.Text="代理检测　检测中…"; message.Text="";
            if(automatic.Checked) {
                target.Text="系统代理　正在读取 Windows 设置…";
                var detection=Task.Run((Func<LocalProxy>)LocalProxy.Detect);
                if(await Task.WhenAny(detection,Task.Delay(6000))!=detection)
                    throw new Exception("读取系统代理超时，请重试或手动输入端口。");
                selected=await detection;
            } else selected=new LocalProxy(IPAddress.Loopback,(int)port.Value);
            if(IsDisposed) return;
            target.Text=(automatic.Checked?"系统代理　":"手动代理　")+selected;
            var snapshot=selected;
            await Task.Run(delegate {ProxyApp.Probe(snapshot);});
            if(IsDisposed) return; connection.Text="代理检测　通过　·　"+selected.Port+" 接受了 HTTPS 隧道请求";
            if(action==LauncherAction.Restart || app==null || !File.Exists(app)) app=await Task.Run((Func<string>)ProxyApp.FindApp);
            if(IsDisposed) return;
            bool running=ProxyApp.IsOpen(app);
            if(running && action!=LauncherAction.Restart) {
                message.Text="ChatGPT 已在运行。保存工作后，点击“重启 ChatGPT”以应用所选端口。";
            } else if(action!=LauncherAction.Check) {
                if(running && !await QuitForRestart(app)) return;
                if(IsDisposed) return;
                if(ProxyApp.IsOpen(app)) throw new Exception("检测到 ChatGPT 已重新打开，请稍后重试。");
                using(var p=Process.Start(ProxyApp.StartInfo(app,snapshot))) {}
                message.Text="已用所选代理发送启动请求。在 ChatGPT 发一条消息，即可查看连接记录。";
            } else message.Text="已找到 ChatGPT。点击“用代理启动 ChatGPT”即可使用所选端口。";
        } catch(Exception e) {
            if(!IsDisposed) {
                if(selected==null) target.Text="系统代理　未取得可用端口";
                if(connection.Text.Contains("检测中")) connection.Text="代理检测　未通过";
                message.Text=e.GetBaseException().Message;
            }
        } finally {checking=false; if(!IsDisposed) {automatic.Enabled=manual.Enabled=start.Enabled=restart.Enabled=test.Enabled=true; port.Enabled=manual.Checked;}}
    }
}
internal static class Program {
    [STAThread] static int Main(string[] args) {
        if(args.Length>0 && args[0]=="--check") {
            try {
                LocalProxy proxy=args.Length==1?LocalProxy.Detect():new LocalProxy(IPAddress.Loopback,Int32.Parse(args[1]));
                Console.WriteLine("Selected: "+proxy); ProxyApp.Probe(proxy); Console.WriteLine("HTTP CONNECT 200");
                string app=ProxyApp.FindApp(); var info=ProxyApp.StartInfo(app,proxy);
                Console.WriteLine("Launch: "+info.Arguments+"; child: "+info.EnvironmentVariables["HTTPS_PROXY"]);
                using(var keep=new TcpClient(proxy.Address.AddressFamily)) {keep.Connect(proxy.Address,proxy.Port);
                    using(var self=Process.GetCurrentProcess()) if(!ProxyApp.ProxyClients(proxy).Contains(self.Id)) throw new Exception("TCP observer test failed.");}
                Console.WriteLine("TCP observer passed"); return 0;
            } catch(Exception e) {Console.Error.WriteLine(e.GetBaseException().Message); return 1;}
        }
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Application.Run(new MainWindow()); return 0;
    }
}
