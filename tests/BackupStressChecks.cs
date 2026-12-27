using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace DriverScope
{
    // Only the in-memory manifest codec and preflight checks run here. Every save
    // and verification callback is synthetic. No backup folder or PnP calls.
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
                Provider="Пример",Inf="OEM"+index+".INF",Version="1.2."+index+".4",Date="29.02.2024"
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
            for (int mode=0;mode<11;mode++)
            {
                progress=saved=verified=0;
                var previous=chain[stop];
                var broken=chain[stop]=Sample(stop);
                if (mode==8) broken.ClassName="Firmware";
                if (mode==9) broken.Inf="";
                if (mode==10) broken.Version="1.2.3.65535";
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
            missing.Inf=missing.Version="";
            int checkedDrivers=0;
            Recovery.SaveBeforeChange(chain.Select((d,i)=>i%2==0 ? missing : d),s=>{},Snapshot,r=>{
                if (r.DeviceId==missing.Id.ToLowerInvariant()) throw new Exception("Unexpected missing driver backup");
                ++checkedDrivers;
                return r.OriginalInf;
            });
            Check(checkedDrivers==chain.Length/2,"skip only unconfigured devices",checkedDrivers);
        }

        public static int Run()
        {
            var suite=new BackupStressChecks();
            suite.Manifests();
            suite.Bindings();
            suite.Sequences();
            return suite.passed;
        }
    }
}
