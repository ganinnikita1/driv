using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace DriverScope
{
    // STA, no windows. All inventories, catalog data, installer results and callbacks are synthetic.
    internal static class DriverStressChecks
    {
        const int Seed=421;
        static int passed;
        static readonly VendorResult[] NoVendors=new VendorResult[0];

        static void Check(bool success,string scenario)
        {
            if (!success) throw new Exception("Driver stress, seed "+Seed+", case "+(passed+1)+": "+scenario);
            ++passed;
        }

        static ComputerSnapshot Computer(int count)
        {
            return new ComputerSnapshot {
                OS="Windows 11", Disconnected=new List<Device>(),
                Devices=Enumerable.Range(1,count).Select(n=>new Device {
                    Name="Adapter "+n, Id=@"PCI\VEN_10DE&DEV_"+n.ToString("X4")+@"\INSTANCE",
                    ClassName="Display", Provider="NVIDIA", Manufacturer="NVIDIA",
                    HardwareIds=new[]{@"PCI\VEN_10DE&DEV_"+n.ToString("X4"),"GROUP_"+((n-1)/4)},
                    CompatibleIds=new[]{"COMPAT_"+n}, Inf="oem"+n+".inf", Signed=true,
                    Version="32.0.15.6094", Date="28.02.2024"
                }).ToList()
            };
        }

        static DriverOffer Offer(Device d,int number)
        {
            return new DriverOffer {
                Id=new Guid(number,0,0,new byte[8]), Revision=1, HardwareId=d.HardwareIds[0],
                Title=d.Name, ClassName=d.ClassName, Version="32.0.15.6200", Date="29.02.2024",
                Eula="Terms", Bytes=1024
            };
        }

        // Independent, character-by-character oracle. No regex, Version parsing or numeric conversion.
        static bool ValidVersion(string input)
        {
            if (input==null) return false;
            string[] parts=input.Split('.');
            if (parts.Length!=4) return false;
            bool nonzero=false;
            foreach (string part in parts)
            {
                if (part.Length<1 || part.Length>5) return false;
                int value=0;
                foreach (char ch in part)
                {
                    if (ch<'0' || ch>'9') return false;
                    value=value*10+(ch-'0');
                }
                if (value>=65535) return false;
                nonzero|=value!=0;
            }
            return nonzero;
        }

        static void Versions()
        {
            var random=new Random(Seed);
            string[] edges={"0","00","1","00001","65534","65535","65536","99999","000001","-1","+2"," 2","2 ","2\n","٢","","2.2"};
            for (int i=0;i<12000;i++)
            {
                var parts=Enumerable.Range(0,4).Select(n=>random.Next(65535).ToString(CultureInfo.InvariantCulture)).ToArray();
                if (i%2==0) parts[random.Next(4)]=edges[random.Next(edges.Length)];
                string value=String.Join(".",parts);
                Version parsed;
                bool ok=BatchEntry.DriverVersion(value,out parsed);
                Check(ok==ValidVersion(value) && (!ok || parsed.Equals(new Version(value))),"DriverVer "+value);
            }
            foreach (var s in new[]{null,"","0.0.0.0","0.00.000.0000","65534.65534.65534.65534",
                new string('1',65536)+".0.0.0","1.2.3.4\0","1.2.3.4\r\n"})
            {
                Version parsed;
                Check(BatchEntry.DriverVersion(s,out parsed)==ValidVersion(s),"boundary DriverVer");
            }
        }

        static void WindowsMatrix()
        {
            string[] versions={"32.0.15.6093","32.0.15.6094","32.0.15.6095","33.0.0.1",
                "32.0.15.65535","33.0","0.0.0.0",null};
            string[] dates={"27.02.2024","28.02.2024","29.02.2024","29.02.2023","",null};
            for (int state=0;state<10;++state)
            for (int v=0;v<versions.Length;++v)
            for (int t=0;t<dates.Length;++t)
            {
                var pc=Computer(1);
                Device d=pc.Devices[0];
                var offer=Offer(d,1);
                offer.Version=versions[v];
                offer.Date=dates[t];
                switch (state)
                {
                    case 1: offer.HardwareId="  "+offer.HardwareId.ToLowerInvariant()+" "; break;
                    case 2: d.HardwareIds=new[]{null,d.HardwareIds[0]}; break;
                    case 3: d.HardwareIds=null; d.CompatibleIds=null; break;
                    case 4: d.ErrorCode=22; break;
                    case 5: d.ClassName="Firmware"; break;
                    case 6: offer.HardwareId=d.CompatibleIds[0]; break;
                    case 7: pc.Devices.Clear(); pc.Disconnected.Add(d); break;
                    case 8: d.Inf=" "; break;
                    case 9: offer.HardwareId=null; break;
                }
                bool eligible=state<=2 && (t==1 || t==2) && (v==2 || v==3 || (v==1 && t==2));
                Check(new BatchEntry(new Review(pc,offer)).Available==eligible,"Windows state "+state+" / "+v+" / "+t);
            }
        }

        static void ReplayIdentity()
        {
            var problems=new List<string>();
            var pc=Computer(1);
            Device d=pc.Devices[0];
            var offer=Offer(d,1);
            offer.Deployment=4;
            offer.BrowseOnly=true;
            offer.Optional=true;
            Func<string> token=()=>new BatchEntry(new Review(pc,offer)).Id;
            string initial=token();
            Action<string> changed=name=>{
                if(initial==token()) problems.Add(name);
                else ++passed;
            };
            offer.Deployment=1;
            changed("deployment mode changed while BrowseOnly");
            offer.Deployment=4;
            offer.BrowseOnly=false;
            changed("BrowseOnly changed while optional");
            offer.BrowseOnly=true;
            d.Signed=false;
            changed("signature lost");
            d.Signed=null;
            changed("signature unavailable");
            d.Signed=true;
            var exact=d.HardwareIds;
            var compatible=d.CompatibleIds;
            d.HardwareIds=new[]{"OTHER"};
            d.CompatibleIds=new[]{offer.HardwareId};
            changed("exact hardware match became compatibility only");
            d.HardwareIds=exact;
            d.CompatibleIds=compatible;
            Check(initial==token(),"same offer restored");
            foreach(string name in new[]{"Net","DISPLAY","Bluetooth","Extension","Сетевой адаптер",null})
            {
                offer.ClassName=name;
                bool conflict=name=="Net" || name=="Bluetooth" || name=="Extension";
                Check(new BatchEntry(new Review(pc,offer)).Available!=conflict,"class comparison "+name);
            }
            if(problems.Count!=0) throw new Exception("Stale approval: "+String.Join(", ",problems));
        }

        static ComputerSnapshot BoundDevices(int count)
        {
            var pc=Computer(count);
            foreach (var d in pc.Devices)
            {
                d.ActiveBinding=true;
                d.HardwareIds=new[]{d.HardwareIds[0],"SHARED","SUFFIX"};
                d.CompatibleIds=new[]{"TARGET","USB"};
            }
            return pc;
        }

        static BatchEntry Approval(ComputerSnapshot pc,bool windows,bool lower=false)
        {
            var d=pc.Devices[0];
            if (windows)
            {
                var offer=Offer(d,1);
                offer.Title="Display package";
                offer.HardwareId=lower?"shared":"SHARED";
                return new BatchEntry(new Review(pc,offer));
            }
            return new BatchEntry(pc,new VendorResult {
                Brand="NVIDIA",Kind="nvidia-exe",Package=true,DeviceId=d.Id,Title="GPU",
                Current=d.Version,Version="620.00",Url="https://www.nvidia.com/",
                DownloadUrl="https://us.download.nvidia.com/Windows/620.00/620.00-desktop-win10-win11-64bit-international-dch-whql.exe"
            });
        }

        static void BindingApprovals()
        {
            foreach (bool windows in new[]{true,false})
            foreach (int count in windows ? new[]{1,4,16} : new[]{1})
            {
                var before=BoundDevices(count);
                var approved=Approval(before,windows);
                Check(approved.Available && approved.Devices.Count==count,"valid approval fixture");
                for (int i=0;i<count;i++)
                foreach (string change in new[]{"active","hardware","compatible","move","missing","extra","case","order","duplicates"})
                {
                    var now=BoundDevices(count);
                    var d=now.Devices[i];
                    switch (change)
                    {
                        case "active": d.ActiveBinding=false; break;
                        case "hardware": d.HardwareIds[2]="OTHER"; break;
                        case "compatible": d.CompatibleIds[1]="OTHER"; break;
                        case "move":
                            // Same flattened values, different hardware/compatible boundary.
                            d.HardwareIds=d.HardwareIds.Take(2).ToArray();
                            d.CompatibleIds=new[]{"SUFFIX","TARGET","USB"}; break;
                        case "missing": d.CompatibleIds=null; break;
                        case "extra": d.HardwareIds=d.HardwareIds.Concat(new[]{"ADDED"}).ToArray(); break;
                        case "case":
                            d.Id=d.Id.ToLowerInvariant();
                            d.HardwareIds=d.HardwareIds.Select(x=>x.ToLowerInvariant()).ToArray();
                            d.CompatibleIds=d.CompatibleIds.Select(x=>x.ToLowerInvariant()).ToArray(); break;
                        case "order": Array.Reverse(d.HardwareIds); Array.Reverse(d.CompatibleIds); break;
                        case "duplicates":
                            d.HardwareIds=d.HardwareIds.Concat(new[]{"shared","SUFFIX"}).ToArray();
                            d.CompatibleIds=new[]{"USB","usb","target","TARGET"}; break;
                    }
                    now.Devices.Reverse();
                    var refreshed=Approval(now,windows,change=="case");
                    bool same=change=="case" || change=="order" || change=="duplicates";
                    Check(refreshed.Available && Recovery.SameBinding(before.Devices[i],d)==same &&
                        (refreshed.Id==approved.Id)==same,(windows?"WUA":"EXE")+" approval "+change+" device "+i);
                }
                var tokens=new HashSet<string>();
                foreach (string[] ids in new string[][]{null,new string[0],new string[]{null},new[]{""}})
                {
                    before.Devices[0].CompatibleIds=ids;
                    Check(tokens.Add(Approval(before,windows).Id),"distinguish missing and empty ID sets");
                }
            }
        }

        static void WindowsCompletion()
        {
            // One WUA package can match multiple connected devices. Each must
            // report its own active binding before we start the next package.
            foreach (int count in new[]{1,2,4,16,64})
            foreach (bool sameVersion in new[]{false,true})
            {
                var pc=Computer(count);
                var offer=Offer(pc.Devices[0],1);
                if (sameVersion) offer.Version=pc.Devices[0].Version;
                foreach(var d in pc.Devices) d.HardwareIds=new[]{offer.HardwareId};
                var entry=new BatchEntry(new Review(pc,offer));
                Check(entry.Available && entry.Devices.Count==count,"valid multi-device fixture");
                Check(QueueEngine.FinishWindows(entry,true,()=>{throw new Exception("inventory before restart");},
                    s=>{throw new Exception("premature success");},inf=>{throw new Exception("premature INF check");}),
                    "defer until restart");
                Func<ComputerSnapshot> installed=()=>{
                    var updated=Computer(count);
                    foreach(var d in updated.Devices)
                    {
                        d.HardwareIds=new[]{null,"  "+offer.HardwareId.ToLowerInvariant()+" "};
                        d.Version=offer.Version; d.Date=offer.Date;
                        d.Inf="oem42.inf"; d.Id=d.Id.ToLowerInvariant(); d.ActiveBinding=true;
                    }
                    return updated;
                };
                var valid=installed();
                valid.Devices.Reverse();
                int reads=0,signatures=0;
                Check(!QueueEngine.FinishWindows(entry,false,()=>{++reads;return valid;},s=>{},
                    inf=>{++signatures;return inf=="oem42.inf";}) && reads==1 && signatures==1,
                    "all expected drivers active");
                foreach (int index in Enumerable.Range(0,count))
                foreach (string change in new[]{"unplug","duplicate","other","wrong date","wrong version","bad version",
                                               "no inf","unknown signature","unsigned","broken","hardware","class",
                                               "missing file","stale WMI","failed signature"})
                {
                    var updated=installed();
                    var d=updated.Devices[index];
                    switch(change)
                    {
                        case "unplug": updated.Devices.RemoveAt(index); break;
                        case "duplicate": updated.Devices.Add(d); break;
                        case "other": d.Id+="XYZ"; break;
                        case "wrong date": d.Date="28.02.2024"; break;
                        case "wrong version": d.Version="31.0.15.6094"; break;
                        case "bad version": d.Version="32."; break;
                        case "no inf": d.Inf=""; break;
                        case "missing file": d.Inf="oem99999999.inf"; break;
                        case "failed signature": d.Inf="oem99.inf"; break;
                        case "stale WMI": d.ActiveBinding=false; break;
                        case "unknown signature": d.Signed=null; break;
                        case "unsigned": d.Signed=false; break;
                        case "broken": d.ErrorCode=43; break;
                        case "hardware": d.HardwareIds=new[]{"OTHER"}; break;
                        case "class": d.ClassName="Net"; break;
                    }
                    int started=0,completed=0;
                    bool stopped=false;
                    try
                    {
                        QueueView.RunSelected(new[]{entry,entry},CancellationToken.None,
                            e=>Task.FromResult(QueueEngine.FinishWindows(e,false,()=>updated,s=>{},
                                inf=>inf=="oem99999999.inf" ? (bool?)null : inf=="oem42.inf")),
                            e=>++started,e=>++completed).GetAwaiter().GetResult();
                    }
                    catch(InvalidOperationException failure)
                    {
                        stopped=failure.Message.Contains(pc.Devices[index].Name) && failure.Message.Contains(offer.Version);
                    }
                    Check(stopped && started==1 && completed==0,change+" after WUA success on target "+index);
                }
            }
        }

        static void RevisionsAndSize()
        {
            var random=new Random(Seed);
            var pc=Computer(2);
            var revisions=Enumerable.Range(1,16).Select(n=>{
                var offer=Offer(pc.Devices[0],1);
                offer.Revision=n;
                offer.Version="32.0.16."+n;
                return new Review(pc,offer);
            }).ToArray();
            for (int i=0;i<64;i++)
            {
                var plan=BatchEntry.Plan(pc,revisions.OrderBy(item=>random.Next()),NoVendors);
                Check(plan.Count==16 && plan.Single(e=>e.Selected).Windows.Offer.Revision==16,"newest revision wins "+i);
            }
            var first=Offer(pc.Devices[0],1);
            var other=Offer(pc.Devices[1],2);
            var entries=new[]{new BatchEntry(new Review(pc,first)),new BatchEntry(new Review(pc,other))};
            foreach (long a in new[]{long.MinValue,-1L,0,1,1024,long.MaxValue-1,long.MaxValue})
            foreach (long b in new[]{long.MinValue,-1L,0,1,1024,long.MaxValue-1,long.MaxValue})
            {
                first.Bytes=a;
                other.Bytes=b;
                decimal sum=Math.Max(a,0)+(decimal)Math.Max(b,0);
                string text=QueueView.EstimatedSize(entries);
                bool hasNumber=sum>0 && sum<=long.MaxValue;
                Check(text.Contains("≈")==hasNumber && (!hasNumber || text.Contains(Review.Size((long)sum))) &&
                    text.Contains("неизвест")==(!hasNumber || a<=0 || b<=0),"aggregate size "+a+" / "+b);
            }
        }

        static bool Overlap(BatchEntry a,BatchEntry b)
        {
            return a.Windows.Offer.Id==b.Windows.Offer.Id ||
                a.Devices.Select(d=>d.Id).Intersect(b.Devices.Select(d=>d.Id),StringComparer.OrdinalIgnoreCase).Any();
        }

        static List<BatchEntry> LargePlan()
        {
            var pc=Computer(384);
            var updates=new List<Review>();
            for (int i=0;i<2048;i++)
            {
                var d=pc.Devices[i%pc.Devices.Count];
                var offer=Offer(d,i+1);
                if (i>=384)
                {
                    offer.Optional=i%3==0;
                    if (i%5==0) offer.HardwareId=d.HardwareIds[1];
                    if (i%7==0) offer.Version="1.0.0.0";
                }
                updates.Add(new Review(pc,offer));
            }
            var plan=BatchEntry.Plan(pc,updates.Concat(updates),NoVendors);
            var chosen=plan.Where(e=>e.Selected).ToList();
            Check(plan.Count==2048 && plan.Select(e=>e.Id).Distinct().Count()==plan.Count &&
                chosen.Count==BatchEntry.Limit && BatchEntry.Consistent(chosen) &&
                chosen.All(e=>e.Available && !e.Windows.Offer.Optional),"4096 offers including duplicates");
            var arguments=new[]{"--batch"}.Concat(chosen.Select(e=>e.Id)).ToArray();
            Check(QueueView.Valid(arguments) && !QueueView.Valid(arguments.Concat(new[]{plan[128].Id}).ToArray()),"batch limit");
            for (int i=1;i<arguments.Length;i++)
            {
                var bad=(string[])arguments.Clone();
                bad[i]=i%2==0 ? bad[1] : bad[i]+"\n";
                Check(!QueueView.Valid(bad),"invalid batch argument "+i);
            }

            var random=new Random(Seed);
            var options=plan.Take(156).Concat(plan.Where(e=>e.Available && e.Devices.Count>1).Take(64)).ToArray();
            var boxes=options.ToDictionary(e=>e,e=>new CheckBox{IsChecked=e.Selected});
            var expected=new HashSet<BatchEntry>(chosen);
            QueueView.BindChoices(boxes,()=>{});
            for (int i=0;i<512;i++)
            {
                BatchEntry next=options[random.Next(options.Length)];
                var conflicts=expected.Where(e=>Overlap(e,next)).ToArray();
                bool enabled=expected.Count<BatchEntry.Limit || conflicts.Length>0;
                bool matches=boxes[next].IsEnabled==enabled;
                if (!expected.Remove(next) && enabled)
                {
                    expected.ExceptWith(conflicts);
                    expected.Add(next);
                }
                boxes[next].IsChecked=boxes[next].IsChecked!=true;
                Check(matches && boxes.All(p=>p.Value.IsChecked==p.Key.Selected && p.Key.Selected==expected.Contains(p.Key)),
                    "WPF selection step "+i);
            }
            foreach (var item in plan) item.Selected=chosen.Contains(item);
            return chosen;
        }

        enum Stop { None, BeforeStart, AtStart, During, CancelledTask, Failure, FaultedTask, Reboot }

        static void QueueOrder(List<BatchEntry> entries)
        {
            foreach (Stop mode in Enum.GetValues(typeof(Stop)))
            for (int position=0;position<(mode==Stop.None || mode==Stop.BeforeStart ? 1 : entries.Count);position++)
            using (var token=new CancellationTokenSource())
            {
                if (mode==Stop.BeforeStart) token.Cancel();
                int starts=0,installs=0,completions=0;
                bool ordered=true,reboot=false,cancelled=false,failed=false;
                var error=new InvalidOperationException("Synthetic failure");
                try
                {
                    reboot=QueueView.RunSelected(entries,token.Token,entry=>{
                        ordered&=starts==installs+1 && installs==completions && entry==entries[installs];
                        if (installs++!=position) return Task.FromResult(false);
                        if (mode==Stop.During) token.Cancel();
                        if (mode==Stop.Failure) throw error;
                        if (mode==Stop.FaultedTask || mode==Stop.CancelledTask)
                        {
                            var pending=new TaskCompletionSource<bool>();
                            if (mode==Stop.FaultedTask) pending.SetException(error);
                            else pending.SetCanceled();
                            return pending.Task;
                        }
                        return Task.FromResult(mode==Stop.Reboot);
                    },entry=>{
                        ordered&=starts==completions && entry==entries[starts];
                        if (starts++==position && mode==Stop.AtStart) token.Cancel();
                    },entry=>{
                        ordered&=installs==completions+1 && entry==entries[completions++];
                    }).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) { cancelled=true; }
                catch (InvalidOperationException ex) { failed=Object.ReferenceEquals(ex,error); }
                bool during=mode==Stop.During;
                bool expectCancel=mode==Stop.AtStart || mode==Stop.BeforeStart || mode==Stop.CancelledTask ||
                    (during && position+1<entries.Count);
                int started=mode==Stop.None ? entries.Count : mode==Stop.BeforeStart ? 0 : position+1;
                Check(ordered && starts==started && installs==started-(mode==Stop.AtStart?1:0) &&
                    completions==(mode==Stop.None ? entries.Count : position+(during?1:0)) &&
                    cancelled==expectCancel && reboot==(mode==Stop.Reboot) &&
                    failed==(mode==Stop.Failure || mode==Stop.FaultedTask),"queue "+mode+" at "+position);
            }
        }

        static void ExitCodes()
        {
            var random=new Random(Seed);
            foreach (var kind in new[]{"nvidia-exe","amd-exe","intel-exe","unknown"})
            foreach (var code in new[]{0,1,1223,1602,1641,3010,173,174,175,182,int.MinValue,int.MaxValue}
                .Concat(Enumerable.Range(0,256).Select(i=>random.Next()*(i%2==0?1:-1))))
            {
                string result;
                try { result=QueueEngine.ExitStatus(kind,code) ? "reboot" : "ok"; }
                catch (OperationCanceledException) { result="cancel"; }
                catch (InvalidOperationException) { result="failure"; }
                string expected=kind=="unknown" ? "failure" : code==0 ? "ok" :
                    code==1602 || code==1223 ? "cancel" :
                    (kind=="nvidia-exe" ? code==1 : code==1641 || code==3010) ? "reboot" : "failure";
                Check(result==expected,"return code "+kind+" / "+code);
            }
        }

        static void Graphics()
        {
            var random=new Random(Seed);
            var pc=Computer(1);
            var device=pc.Devices[0];
            for (int i=0;i<512;i++)
            {
                int installed=random.Next(10100,99900);
                int offered=installed+random.Next(-5,6);
                string release=(offered/100)+"."+(offered%100).ToString("00",CultureInfo.InvariantCulture);
                device.Version="32.0."+(10+installed/10000)+"."+(installed%10000);
                var vendor=new VendorResult {
                    Brand="NVIDIA", Kind="nvidia-exe", Package=true, DeviceId=device.Id,
                    Current=device.Version, Title="Test", Version=release, Url="https://www.nvidia.com/",
                    DownloadUrl="https://us.download.nvidia.com/Windows/"+release+"/"+release+
                        "-desktop-win10-win11-64bit-international-dch-whql.exe"
                };
                var item=new BatchEntry(pc,vendor);
                var after=Computer(1).Devices[0];
                after.Version="32.0."+(10+offered/10000)+"."+(offered%10000);
                bool ok=offered>installed;
                bool confirmed=QueueEngine.Confirmed(item,after);
                after.Signed=false;
                Check(item.Available==ok && confirmed==ok && !QueueEngine.Confirmed(item,after),"NVIDIA "+installed+" -> "+offered);
            }

            device.Provider=device.Manufacturer="AMD";
            device.Id=@"PCI\VEN_1002&DEV_1234\INSTANCE";
            device.HardwareIds=new[]{@"PCI\VEN_1002&DEV_1234"};
            var amd=new VendorResult {
                Brand="AMD", Kind="amd-exe", Package=true, DeviceId=device.Id, Title="Test",
                Version="25.9.1", Url="https://www.amd.com/en/support/",
                DownloadUrl="https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.9.1-win11-b.exe"
            };
            for (int i=0;i<256;i++)
            {
                int n=random.Next(2,65520);
                amd.Current=device.Version="32.0.15."+n;
                int minimum=n+random.Next(-1,3);
                amd.NativeFloor="32.0.15."+minimum;
                amd.NativeChoices=amd.NativeFloor+"|32.0.15."+(minimum+1);
                var item=new BatchEntry(pc,amd);
                amd.NativeChoices+="|32.0.15."+(minimum-1);
                Check(item.Available==(minimum>n) && !new BatchEntry(pc,amd).Available,"AMD minimum "+minimum);
            }
        }

        public static int Run()
        {
            passed=0;
            Versions();
            WindowsMatrix();
            ReplayIdentity();
            BindingApprovals();
            WindowsCompletion();
            RevisionsAndSize();
            QueueOrder(LargePlan());
            ExitCodes();
            Graphics();
            return passed;
        }
    }
}
