using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
internal class MemoryFixture:Form
{
    readonly string mode;
    readonly EventWaitHandle ready;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer {Interval=1000};
    readonly byte[] memory=new byte[48*1024*1024];
    int ticks;
    bool allow;
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get {var cp=base.CreateParams;cp.ExStyle=(cp.ExStyle & ~0x40000)|0x08000000|0x80;return cp;}}
    MemoryFixture(string mode,EventWaitHandle ready){
        this.mode=mode;this.ready=ready;
        StartPosition=FormStartPosition.Manual;
        FormBorderStyle=FormBorderStyle.None;
        Location=new Point(-32000,-32000);
        Size=new Size(2,2);
        Opacity=0;
        for(int i=0;i<memory.Length;i+=4096) memory[i]=127;
        timer.Tick+=(s,e)=>{if(++ticks>12 || ((mode=="veto" || mode=="multi" || mode=="tray") && ticks>=3)) {allow=true;Close();}};
        Shown+=(s,e)=>{
            if(mode=="extra")return;
            timer.Start();
            if(mode=="veto") FormClosing+=(x,y)=>{if(!allow)y.Cancel=true;};
            BeginInvoke((Action)(()=>{
                if(mode=="tray") Hide();
                if(mode=="multi")new MemoryFixture("extra",ready).Show();
                ready.Set();
                if(mode=="hung"){
                    BeginInvoke((Action)(()=>GC.KeepAlive(memory)));
                    Thread.Sleep(8100);
                }
            }));
        };
    }
    [STAThread] static int Main(string[] args){
        Guid id;
        if(args.Length!=2 || !args[0].StartsWith("ram-",StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[0].Substring(4),"N",out id)) return 1;
        using(var signal=EventWaitHandle.OpenExisting(args[0])){
            Application.Run(new MemoryFixture(args[1],signal));
        }
        return 0;
    }
}
