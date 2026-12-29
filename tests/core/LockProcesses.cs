#if DRIV_LOCK_TEST
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace DriverScope
{
    // Compiled exclusively by run-lock.ps1 against the isolated production class.
    internal static class LockProcesses
    {
        const int Acquired=0, Blocked=10, Recovered=11, OwnerExited=37, Failure=70;
        const int Timeout=30000, Contenders=8;
        static int children, launches, refusals, recoveries;
        internal static string Name { get; private set; }

        static void Check(bool state,string message)
        {
            if (!state) throw new Exception(message);
        }

        static void Wait(WaitHandle handle,string phase)
        {
            Check(handle.WaitOne(Timeout),"Timeout waiting for "+phase);
        }

        static int Child(string role,string nonce,string architecture)
        {
            Guid id;
            Check(Guid.TryParseExact(nonce,"N",out id) && id!=Guid.Empty,"Invalid test ID.");
            Name=@"Local\driv-tests-"+id.ToString("N");
            Check((Environment.Is64BitProcess?"x64":"x86")==architecture,"Wrong process architecture.");
            using (var arrivals=Semaphore.OpenExisting(Name+".arrivals"))
            using (var start=EventWaitHandle.OpenExisting(Name+".start"))
            using (var finish=EventWaitHandle.OpenExisting(Name+".finish"))
            {
                if (role=="race")
                {
                    arrivals.Release();
                    Wait(start,"all competitors");
                }
                int abandoned=0, fakeLaunches=0;
                // Observe the exception caught by InstallationLock without consuming
                // the abandoned state by acquiring the mutex ourselves.
                AppDomain.CurrentDomain.FirstChanceException+=(sender,e)=>{
                    if (e.Exception is AbandonedMutexException) ++abandoned;
                };
                InstallationLock held=null;
                try
                {
                    try { held=new InstallationLock(); }
                    catch (InvalidOperationException) { /* Another process owns it. */ }
                    if (held!=null) ++fakeLaunches;
                    if (role=="race")
                    {
                        arrivals.Release();
                        Wait(finish,"all acquisition attempts");
                    }
                    else if (role=="owner" || role=="abandon")
                    {
                        Check(fakeLaunches==1 && abandoned==0,"Owner failed to acquire a fresh lock.");
                        arrivals.Release();
                        Wait(start,"release request");
                        if (role=="abandon")
                        {
                            // Only this test child exits. Its finally block must not run.
                            Environment.Exit(OwnerExited);
                        }
                        held.Dispose();
                        held.Dispose();
                        arrivals.Release();
                        Wait(finish,"successor while owner is still alive");
                    }
                    else Check(role=="probe","Unexpected process role.");
                    Check(abandoned==0 || (abandoned==1 && fakeLaunches==1),"Abandoned acquisition failed.");
                    return fakeLaunches==0 ? Blocked : abandoned==1 ? Recovered : Acquired;
                }
                finally { if (held!=null) held.Dispose(); }
            }
        }

        sealed class Group : IDisposable
        {
            readonly string nonce=Guid.NewGuid().ToString("N");
            readonly List<Process> workers=new List<Process>();
            readonly Mutex anchor;
            readonly Semaphore arrivals;
            public readonly EventWaitHandle Start,Finish;

            public Group()
            {
                Name=@"Local\driv-tests-"+nonce;
                // Keep the object alive across owner exit. Otherwise the next
                // process might simply create a new mutex and hide a broken recovery.
                bool fresh;
                anchor=new Mutex(false,Name,out fresh);
                Check(fresh,"Test name already in use.");
                arrivals=new Semaphore(0,Contenders,Name+".arrivals");
                Start=new EventWaitHandle(false,EventResetMode.ManualReset,Name+".start");
                Finish=new EventWaitHandle(false,EventResetMode.ManualReset,Name+".finish");
            }

            public Process Spawn(string arch,string role)
            {
                string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"lock-"+arch+".exe");
                var process=Process.Start(new ProcessStartInfo(exe,role+" "+nonce+" "+arch) {
                    UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true
                });
                Check(process!=null,"Test child did not start.");
                workers.Add(process);
                ++children;
                return process;
            }

            public void Arrivals(int count)
            {
                for (int i=0;i<count;i++) Wait(arrivals,"test child signal");
            }

            public void Dispose()
            {
                // A failed assertion must also release waiters. Never kill a process.
                Start.Set();
                Finish.Set();
                foreach (var process in workers)
                {
                    process.WaitForExit(Timeout);
                    process.Dispose();
                }
                Start.Dispose();
                Finish.Dispose();
                arrivals.Dispose();
                anchor.Dispose();
            }
        }

        static int Outcome(Process process)
        {
            Check(process.WaitForExit(Timeout),"Test child did not exit.");
            int code=process.ExitCode;
            Check(code==Acquired || code==Recovered || code==OwnerExited || code==Blocked,
                "Child failed ("+code+"): "+process.StandardError.ReadToEnd());
            if (code==Blocked) ++refusals;
            else ++launches;
            if (code==Recovered) ++recoveries;
            return code;
        }

        static void OwnerTest(string arch,bool abandon)
        {
            using (var g=new Group())
            {
                var owner=g.Spawn(arch,abandon?"abandon":"owner");
                g.Arrivals(1);
                var a=g.Spawn("x86","probe");
                var b=g.Spawn("x64","probe");
                Check(Outcome(a)==Blocked && Outcome(b)==Blocked,"Lock permitted an overlapping installation.");
                g.Start.Set();
                if (abandon) Check(Outcome(owner)==OwnerExited,"Expected test owner exit with the lock held.");
                else g.Arrivals(1);
                string opposite=arch=="x86"?"x64":"x86";
                Check(Outcome(g.Spawn(opposite,"probe"))==(abandon?Recovered:Acquired),
                    "Unexpected lock handover from "+arch+" to "+opposite);
                Check(Outcome(g.Spawn(arch,"probe"))==Acquired,"Successor did not release the lock.");
                if (!abandon)
                {
                    Check(!owner.HasExited,"Owner exited before explicit release was checked.");
                    g.Finish.Set();
                    Check(Outcome(owner)==Acquired,"Owner did not exit cleanly.");
                }
            }
        }

        static void Race()
        {
            using (var g=new Group())
            {
                var racers=new Process[Contenders];
                for (int i=0;i<racers.Length;i++) racers[i]=g.Spawn(i%2==0?"x86":"x64","race");
                g.Arrivals(Contenders);
                g.Start.Set();
                g.Arrivals(Contenders);
                g.Finish.Set();
                int winners=0;
                foreach (var child in racers)
                {
                    int code=Outcome(child);
                    Check(code==Blocked || code==Acquired,"Unexpected race result.");
                    if (code==Acquired) ++winners;
                }
                Check(winners==1,"Expected exactly one winner, got "+winners);
            }
        }

        static int Main(string[] args)
        {
            try
            {
                if (args.Length==3) return Child(args[0],args[1],args[2]);
                Check(args.Length==1 && Environment.Is64BitProcess,"Expected the x64 test coordinator.");
                int rounds=Int32.Parse(args[0]);
                Check(rounds>=1 && rounds<=20,"Invalid round count.");
                for (int round=1;round<=rounds;round++)
                {
                    foreach (string arch in new[]{"x86","x64"})
                    {
                        OwnerTest(arch,false);
                        OwnerTest(arch,true);
                    }
                    Race();
                    Console.WriteLine("PASS round {0}: x86/x64 release, abandoned handover and {1}-process race.",round,Contenders);
                }
                Check(children==rounds*28 && launches==rounds*13 && refusals==rounds*15 && recoveries==rounds*2,
                    "Unexpected totals.");
                Console.WriteLine("PASS: children={0}, fake launches={1}, blocked={2}, verified abandoned recoveries={3}.",
                    children,launches,refusals,recoveries);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return Failure; }
        }
    }
}
#endif
