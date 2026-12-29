using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace DriverScope
{
    // In-memory manifests, device snapshots, backup records and installation handles.
    // No backup folder, registry, WMI or SetupAPI calls.
    internal sealed class BackupStressChecks
    {
        const string Key="12345678-9abc-4def-8123-456789abcdef";
        int passed;
        void Check(bool success,string context,int item)
        {
            if (!success) throw new Exception("Backup stress failed: "+context+" #"+item);
            ++passed;
        }

        static Device Sample(int index)
        {
            return new Device {
                Id=@"PCI\TEST\"+index,Name="Адаптер Wi-Fi <"+index+"> & \"Test\"",ClassName="Net",
                Provider="Пример",Inf="OEM"+index+".INF",Version="1.2."+index+".4",Date="29.02.2024",ActiveBinding=true
            };
        }

        static BackupRecord Snapshot(Device d)
        {
            return new BackupRecord {
                Key=Key,Name=d.Name,DeviceId=d.Id.ToLowerInvariant(),Provider=d.Provider,
                Inf=d.Inf.ToLowerInvariant(),OriginalInf="test.inf",Version=d.Version,Date=d.Date,
                Digest=new string('b',64),Created=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc)
            };
        }

        static BackupRecord RoundTrip(BackupRecord record,string key,int trim)
        {
            using (var stream=new MemoryStream())
            {
                BackupStore.WriteManifest(stream,record);
                if (trim!=0) stream.SetLength(Math.Max(0,stream.Length-trim));
                stream.Position=0;
                return BackupStore.ReadManifest(stream,key);
            }
        }

        static bool Refused(BackupRecord record,string key,int trim)
        {
            try { RoundTrip(record,key,trim); return false; }
            catch (XmlException) { return true; }
            catch (InvalidDataException) { return true; }
        }

        void Manifests()
        {
            for (int i=0;i<256;i++)
            {
                var r=Snapshot(Sample(i));
                r.Name+="\n\t"+new string('Ж',i);
                r.OriginalInf="пакет"+i+".inf";
                r.Created=r.Created.AddTicks(i*341);
                var actual=RoundTrip(r,Key,0);
                Check(actual.Name==r.Name && actual.DeviceId==r.DeviceId && actual.Version==r.Version &&
                    actual.Provider==r.Provider && actual.Inf==r.Inf && actual.OriginalInf==r.OriginalInf &&
                    actual.Digest==r.Digest && actual.Date==r.Date && actual.Created.ToUniversalTime()==r.Created,
                    "Unicode manifest round trip",i);
                Check(Refused(r,Key,1+i),"truncated manifest",i);
                Check(Refused(r,Key+i,0),"mismatched backup selector",i);
                r.Digest=r.Digest.Substring(0,i%64)+"g"+r.Digest.Substring(i%64+1);
                Check(Refused(r,Key,0),"invalid digest character",i);
            }
            int index=0;
            foreach (string prefix in new[]{"COM","lPt"})
            foreach (char digit in "123456789¹²³")
            foreach (string suffix in new[]{".inf",".setup.INF"," .inf"})
            foreach (bool original in new[]{true,false})
            {
                var r=Snapshot(Sample(index));
                if (original) r.OriginalInf=prefix+digit+suffix;
                else r.Inf=prefix+digit+suffix;
                Check(Refused(r,Key,0),"reserved Windows filename",index++);
            }
            foreach (string valid in new[]{"COM10.inf","Lpt11.inf","mouse-aux.inf","conexant.inf","example.INF"})
            {
                var r=Snapshot(Sample(index));
                r.OriginalInf=valid;
                Check(RoundTrip(r,Key,0).OriginalInf==valid,"ordinary INF names",index++);
            }
        }

        void Bindings()
        {
            for (int i=0;i<512;i++)
            {
                var d=Sample(i);
                var current=Sample(i);
                current.Inf=current.Inf.ToLowerInvariant();
                current.Id=current.Id.ToLowerInvariant();
                string token=Recovery.Token(d);
                Check(Recovery.SameBinding(d,current) && Recovery.Token(current)==token,"unchanged identity",i);
                Check(Recovery.ValidCommand(new[]{"--restore",token,Key}) &&
                    Recovery.ValidCommand(new[]{"--rollback",token}) &&
                    !Recovery.ValidCommand(new[]{"--restore",token,Key,"extra"}) &&
                    !Recovery.ValidCommand(new[]{"--rollback",token+" "}) &&
                    !Recovery.ValidCommand(new[]{"--restore",token,Key.ToUpperInvariant()}),"command format",i);
                switch (i%7)
                {
                    case 0: current.Provider+="X"; break;
                    case 1: current.Inf="different.inf"; break;
                    case 2: current.Version="3.1.1.1"; break;
                    case 3: current.Id+="X"; break;
                    case 4: current.Date="28.02.2024"; break;
                    case 5: current.ClassName="Firmware"; break;
                    case 6: current.ErrorCode=22; break;
                }
                Check(!Recovery.SameBinding(d,current),"changed active binding",i);
                string next="1.2."+(i+1).ToString(CultureInfo.InvariantCulture)+".0";
                Check(Recovery.OlderOrSame(d,d.Version,"01.03.2024") &&
                    Recovery.OlderOrSame(d,next,"28.02.2024") && !Recovery.OlderOrSame(d,next,d.Date),"downgrade guard",i);
            }
        }

        void Sequences()
        {
            var chain=Enumerable.Range(0,2048).Select(Sample).ToArray();
            int progress=0,saved=0,verified=0;
            Recovery.SaveBeforeChange(chain,s=>++progress,d=>{
                if (saved!=verified || progress!=saved+1 || d!=chain[saved])
                    throw new Exception("Backup order changed at "+saved);
                ++saved;
                return Snapshot(d);
            },r=>{
                Check(saved==verified+1 && r.Version==chain[verified].Version,"verified before next backup",verified);
                ++verified;
                return r.OriginalInf;
            });
            Check(verified==chain.Length,"complete backup chain",verified);

            foreach (int stop in new[]{0,1,127,1023,2047})
            for (int mode=0;mode<12;mode++)
            {
                progress=saved=verified=0;
                var previous=chain[stop];
                var broken=chain[stop]=Sample(stop);
                if (mode==8) broken.ClassName="Firmware";
                if (mode==9) broken.Inf="";
                if (mode==10) broken.Version="1.2.3.65535";
                if (mode==11) broken.ActiveBinding=false;
                Type failure=null;
                try
                {
                    Recovery.SaveBeforeChange(chain,s=>++progress,d=>{
                        var r=Snapshot(d);
                        if (saved++==stop)
                        {
                            switch (mode)
                            {
                                case 0: throw new IOException("Synthetic write failure");
                                case 1: return null;
                                case 2: r.DeviceId+="other"; break;
                                case 3: r.Version="9.9.9.9"; break;
                                case 4: r.Date="01.03.2024"; break;
                                case 5: r.Inf="other.inf"; break;
                            }
                        }
                        return r;
                    },r=>{
                        if (verified++==stop)
                        {
                            if (mode==6) throw new InvalidDataException("Synthetic integrity failure");
                            if (mode==7) return " ";
                        }
                        return r.OriginalInf;
                    });
                }
                catch (InvalidOperationException ex) { failure=ex.GetType(); }
                catch (InvalidDataException ex) { failure=ex.GetType(); }
                catch (IOException ex) { failure=ex.GetType(); }
                finally { chain[stop]=previous; }
                var expected=mode>=8 ? typeof(InvalidOperationException) : mode==0 ? typeof(IOException) : typeof(InvalidDataException);
                Check(failure==expected && progress==saved && saved==stop+(mode>=8 ? 0 : 1) &&
                    verified==stop+(mode==6 || mode==7 ? 1 : 0),"stop on first failure",stop*100+mode);
            }

            var missing=Sample(0);
            missing.ErrorCode=28;
            missing.ActiveBinding=false;
            missing.Inf=missing.Version="";
            int checkedDrivers=0;
            Recovery.SaveBeforeChange(chain.Select((d,i)=>i%2==0 ? missing : d),s=>{},Snapshot,r=>{
                if (r.DeviceId==missing.Id.ToLowerInvariant()) throw new Exception("Unexpected missing driver backup");
                ++checkedDrivers;
                return r.OriginalInf;
            });
            Check(checkedDrivers==chain.Length/2,"skip only unconfigured devices",checkedDrivers);
        }

        sealed class Scenario
        {
            public readonly string Mode;
            public readonly BackupRecord Copy;
            public Device Live;
            public int Saved, Staged, Confirmed, Applied, Handles, Disposed;
            public bool Accept=true, Reboot, CancelPicker;
            public byte FileHash=1;
            public string Signer="Publisher", Version="1.3.1.0", Date="02.03.2024", Description="Adapter";
            public Action<string> On=step=>{};
            bool Returning { get { return Mode=="published" || Mode=="restore"; } }

            public static Device Present()
            {
                var d=Sample(1);
                d.Signed=true;
                d.HardwareIds=new[]{"PCI\\EXACT","PCI\\FAMILY"};
                d.CompatibleIds=new[]{"PCI\\CLASS"};
                return d;
            }

            public Scenario(string mode)
            {
                Mode=mode;
                Live=Present();
                Copy=Snapshot(Live);
                if (Returning) { Version="1.0.0.1"; Date="01.01.2024"; }
                Copy.Version=Version;
                Copy.Date=Date;
                Copy.Inf="oem20.inf";
            }

            sealed class Target : IDriverTarget
            {
                readonly Scenario test;
                readonly bool preview;
                public Target(Scenario test)
                {
                    this.test=test;
                    preview=++test.Handles==1 && test.Mode!="rollback";
                }
                public string Version { get { return test.Version; } }
                public string Date { get { return test.Date; } }
                public string Provider { get { return test.Copy.Provider; } }
                public string Description { get { return test.Description; } }
                public void Select(string path)
                {
                    if (!preview && path!="published.inf") throw new Exception("Unstaged target");
                    test.On(preview ? "preview" : "select");
                }
                public bool Install(IntPtr parent)
                {
                    if (preview || test.Mode=="rollback") throw new Exception("Unexpected install");
                    ++test.Applied;
                    return test.Reboot;
                }
                public bool Rollback(IntPtr parent)
                {
                    if (test.Mode!="rollback") throw new Exception("Unexpected rollback");
                    ++test.Applied;
                    return test.Reboot;
                }
                public void Dispose() { ++test.Disposed; }
            }

            public bool Run()
            {
                int verifies=0;
                var calls=new Recovery.Services {
                    Read=()=>new ComputerSnapshot { Devices=(Live==null ? new Device[0] : new[]{Live}).ToList() },
                    Save=d=>{ ++Saved; On("save"); return Snapshot(d); },
                    Verify=r=>{
                        if (r==Copy) On(++verifies==1 ? "source" : "reverify");
                        else On("saved");
                        return r==Copy ? "backup.inf" : "current.inf";
                    },
                    Lookup=key=>key==Copy.Key ? Copy : null,
                    Published=(name,path)=>Mode=="published" ? "published.inf" : null,
                    LocalFile=path=>path==@"C:\input.inf",
                    Hash=path=>new[]{FileHash}, Signer=path=>Signer,
                    Stage=path=>{++Staged;On("stage");return "published.inf";},
                    Open=id=>{On(Handles==0 && Mode!="rollback" ? "open-preview" : "open");return new Target(this);}
                };
                string token=Recovery.Token(Live);
                var args=Returning ? new[]{"--restore",token,Key} : new[]{"--"+Mode,token};
                return Recovery.Execute(args,IntPtr.Zero,progress=>{
                    if (Confirmed==0) return;
                    On(Saved==0 ? "before-save" : (Mode=="rollback" || Handles==2) ? "before-apply" : "before-stage");
                },d=>{ On("pick");return CancelPicker ? null : @"C:\input.inf"; },
                (title,prompt)=>{++Confirmed;On("confirm");return Accept;},calls);
            }

            public bool Stopped()
            {
                try { Run(); return false; }
                catch (InvalidOperationException) {}
                catch (InvalidDataException) {}
                catch (OperationCanceledException) {}
                return Applied==0 && Handles==Disposed;
            }
        }

        void RecoverySteps()
        {
            int i=0;
            foreach (string mode in new[]{"inf","restore","published","rollback"})
            {
                bool needsStage=mode=="inf" || mode=="restore";
                var stale=new Scenario(mode);
                stale.Live.ActiveBinding=false;
                Check(stale.Stopped() && stale.Saved==0 && stale.Staged==0,
                    "unverified existing driver "+mode,i++);
                foreach (bool reboot in new[]{false,true})
                {
                    var ok=new Scenario(mode){ Reboot=reboot };
                    Check(ok.Run()==reboot && ok.Confirmed==1 && ok.Saved==1 && ok.Applied==1 &&
                        ok.Staged==(needsStage?1:0) && ok.Handles==ok.Disposed,"successful "+mode,i++);
                }
                var cancel=new Scenario(mode){ Accept=false };
                Check(cancel.Stopped() && cancel.Confirmed==1 && cancel.Saved==0 && cancel.Staged==0,
                    "cancel confirmation "+mode,i++);

                var steps=new[]{"confirm","before-save","save","saved","open","before-apply"}.ToList();
                if (mode!="rollback") steps.AddRange(new[]{"preview","before-stage","select"});
                if (mode=="inf") steps.Add("pick");
                if (mode=="restore" || mode=="published") steps.AddRange(new[]{"source","reverify"});
                if (needsStage) steps.Add("stage");
                foreach (string point in steps)
                foreach (string change in new[]{"gone","other","stale","unsigned","hardware","compatible","version","class"})
                {
                    var state=new Scenario(mode);
                    bool hit=false;
                    state.On=step=>{
                        if (point!=step) return;
                        hit=true;
                        var d=state.Live=Scenario.Present();
                        switch(change)
                        {
                            case "gone": state.Live=null;break;
                            case "other": d.Id+="2";break;
                            case "stale": d.ActiveBinding=false;break;
                            case "unsigned": d.Signed=null;break;
                            case "hardware": d.HardwareIds[0]="PCI\\OTHER";break;
                            case "compatible": d.CompatibleIds=null;break;
                            case "version": d.Version="1.3.0.0";break;
                            case "class": d.ClassName="Firmware";break;
                        }
                    };
                    bool beforePrompt=point=="pick" || point=="source" || point=="preview";
                    bool beforeWrite=beforePrompt || point=="confirm" || point=="before-save";
                    bool beforeStage=beforeWrite || point=="save" || point=="saved" || point=="before-stage" || point=="reverify";
                    Check(state.Stopped() && hit && (!beforePrompt || state.Confirmed==0) &&
                        (!beforeWrite || state.Saved==0) && (!beforeStage || state.Staged==0),
                        mode+" changed "+change+" at "+point,i++);
                }

                if (mode=="rollback") continue;
                foreach (string point in new[]{"confirm","saved","stage","open","select","before-apply"})
                foreach (string change in new[]{"bytes","signer","description","date","version"})
                {
                    if (point=="stage" && !needsStage) continue;
                    var state=new Scenario(mode);
                    bool hit=false;
                    state.On=step=>{
                        if (step!=point) return;
                        hit=true;
                        switch(change)
                        {
                            case "bytes": ++state.FileHash;break;
                            case "signer": state.Signer="Other";break;
                            case "description": state.Description="Other";break;
                            case "date": state.Date="";break;
                            case "version": state.Version="1.9.9.9";break;
                        }
                    };
                    bool early=(point=="confirm" || point=="saved") && (change=="bytes" || change=="signer");
                    Check(state.Stopped() && hit && (!early || state.Staged==0),
                        mode+" package "+change+" at "+point,i++);
                }
            }
            var pick=new Scenario("inf"){ CancelPicker=true };
            Check(pick.Stopped() && pick.Confirmed==0 && pick.Saved==0 && pick.Handles==0,"cancel picker",i++);
            var missing=new Scenario("rollback");
            missing.Live.Inf=missing.Live.Version="";
            missing.Live.ActiveBinding=false;
            missing.Live.ErrorCode=28;
            Check(missing.Stopped() && missing.Confirmed==0,"rollback without active package",i++);
            var undated=new Scenario("restore"){ Date="" };
            Check(undated.Stopped() && undated.Confirmed==0,"known backup date missing in INF",i++);
            foreach (string mode in new[]{"restore","published"})
            {
                var other=new Scenario(mode);
                other.Copy.DeviceId+="other";
                Check(other.Stopped() && other.Confirmed==0 && other.Saved==0 && other.Staged==0,"different backup device",i++);
                foreach (string point in new[]{"source","save","saved","reverify","select"})
                {
                    var broken=new Scenario(mode);
                    bool hit=false;
                    broken.On=step=>{ if (point==step) {hit=true;throw new InvalidDataException("Synthetic failure");} };
                    Check(broken.Stopped() && hit && (point=="select" || broken.Staged==0),"recovery failure at "+point,i++);
                }
            }
            foreach (string version in new[]{"1.0.0.1","0.0.0.0","1.2.3.65535"})
            {
                var fresh=new Scenario("inf"){ Version=version };
                fresh.Live.Inf=fresh.Live.Version=fresh.Live.Date="";
                fresh.Live.ActiveBinding=false;
                fresh.Live.Signed=null;
                fresh.Live.ErrorCode=28;
                if (version=="1.0.0.1")
                    Check(!fresh.Run() && fresh.Saved==0 && fresh.Applied==1 && fresh.Handles==fresh.Disposed,
                        "first setup with no previous package",i++);
                else Check(fresh.Stopped() && fresh.Confirmed==0 && fresh.Staged==0,"invalid initial driver version",i++);
            }
            var alternate=Scenario.Present();
            alternate.HardwareIds=new[]{"pci\\family","PCI\\EXACT"};
            Check(Recovery.SameBinding(Scenario.Present(),alternate),"case and order of IDs",i++);
        }

        public static int Run()
        {
            var suite=new BackupStressChecks();
            suite.Manifests();
            suite.Bindings();
            suite.Sequences();
            suite.RecoverySteps();
            return suite.passed;
        }
    }
}
