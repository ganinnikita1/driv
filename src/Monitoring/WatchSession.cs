using System;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Reflection;

namespace DriverScope
{
    // One schedule per user and executable. No paths or driver data are accepted from the wake-up signal.
    internal static class WatchSession
    {
        internal static int Run(Application app, bool startup)
        {
            if (startup && !WatchSettings.LaunchAllowed) return 0;
            string sid;
            bool elevated;
            using (var user=WindowsIdentity.GetCurrent())
            {
                sid=user.User.Value;
                elevated=new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
            }
            if (startup && elevated) return 0;
            string key=@"Local\driv.window."+sid+"."+BatchEntry.Hash(new[]{
                Assembly.GetExecutingAssembly().Location.ToUpperInvariant(),elevated.ToString()});
            bool first;
            using (var wake=new EventWaitHandle(false,EventResetMode.AutoReset,key,out first))
            {
                if (!first)
                {
                    if (!startup) wake.Set();
                    return 0;
                }
                var main=new Dashboard();
                main.OfferSetup();
                app.MainWindow=main.Window;
                var reg=ThreadPool.RegisterWaitForSingleObject(wake,(s,timedOut) => {
                    if (!app.Dispatcher.HasShutdownStarted)
                        app.Dispatcher.BeginInvoke(new Action(main.Reveal));
                },null,Timeout.Infinite,false);
                try
                {
                    bool hidden=main.StartWatching(app,startup,elevated);
                    if (startup && !hidden) return 0;
                    return hidden ? app.Run() : app.Run(main.Window);
                }
                finally { reg.Unregister(null); main.StopWatching(); }
            }
        }
    }
}
