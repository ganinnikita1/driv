using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace DriverScope
{
    // No HTTP requests, filesystem, native verification or installer calls.
    // The limit cases use counters. Only small cases actually store the bytes.
    internal sealed class TransferFaultChecks
    {
        const long Limit=6L*1024*1024*1024;
        const int Seed=420319;
        int passed;
        void Check(bool success,string context,int item)
        {
            if (!success) throw new Exception("Transfer failed: "+context+" #"+item+" seed "+Seed);
            ++passed;
        }

        sealed class Source : MemoryStream
        {
            readonly int chunk;
            readonly long size;
            public readonly byte[] Data;
            public int Reads;
            public bool Eof;
            public Action<int> OnRead;
            long delivered;

            public Source(long length,int fragment)
            {
                chunk=fragment;
                size=length;
                if (size>300000) return;
                Data=new byte[(int)size];
                new Random(Seed+(int)size).NextBytes(Data);
                if (size>0) Data[0]=(byte)'M';
                if (size>1) Data[1]=(byte)'Z';
            }

            public override int Read(byte[] buffer,int offset,int count)
            {
                ++Reads;
                int n=(int)Math.Min(size-delivered,Math.Min(count,chunk));
                if (Data!=null) Buffer.BlockCopy(Data,(int)delivered,buffer,offset,n);
                else if (delivered==0) { buffer[offset]=(byte)'M'; buffer[offset+1]=(byte)'Z'; }
                delivered+=n;
                Eof=n==0;
                if (OnRead!=null) OnRead(Reads);
                return n;
            }
        }

        sealed class Destination : MemoryStream
        {
            public bool CountOnly;
            public long Bytes;
            public int Writes;
            public Action<int> BeforeWrite,AfterWrite;
            public override void Write(byte[] buffer,int offset,int count)
            {
                ++Writes;
                if (BeforeWrite!=null) BeforeWrite(Writes);
                if (!CountOnly) base.Write(buffer,offset,count);
                Bytes+=count;
                if (AfterWrite!=null) AfterWrite(Writes);
            }
        }

        sealed class Probe
        {
            public readonly Source Input;
            public readonly Destination Output;
            public long Reported=-1;
            public int Reports,Tick;
            public Action<long> OnProgress;
            public Probe(long length,int fragment)
            {
                Input=new Source(length,fragment);
                Output=new Destination {CountOnly=Input.Data==null};
            }

            public Exception Run(long expected,CancellationToken cancel=default(CancellationToken))
            {
                try
                {
                    PackageDownload.CopyBody(Input,Output,expected,(done,total)=>{
                        if (total!=expected || done!=Output.Bytes || done<=Reported || (Reports==0 && done!=0) ||
                            (expected>0 && done==expected && !Input.Eof))
                            throw new Exception("Invalid progress at "+done+" of "+expected);
                        Reported=done;
                        ++Reports;
                        if (OnProgress!=null) OnProgress(done);
                    },cancel,()=>Input.Reads*(long)Tick);
                    return null;
                }
                catch (Exception ex) { return ex; }
            }
        }

        void Bodies()
        {
            int index=0;
            foreach (int length in new[]{2,3,41,131071,131072,131073,262145})
            foreach (int fragment in new[]{1,2,7,127,1024,131071,131072,262144})
            foreach (long expected in new long[]{length,-1})
            {
                var probe=new Probe(length,fragment) { Tick=index%4==0 ? 150 : index%4==1 ? 149 : 0 };
                var error=probe.Run(expected);
                Check(error==null && probe.Input.Eof && probe.Output.Bytes==length && probe.Reported==length &&
                    probe.Reports>=2 && (probe.Tick!=0 || probe.Reports==2) &&
                    probe.Input.Data.SequenceEqual(probe.Output.ToArray()),"chunked body "+error,index++);
            }

            foreach (long expected in new[]{Limit,-1L})
            foreach (int extra in new[]{0,1})
            {
                var probe=new Probe(Limit+extra,131072);
                var error=probe.Run(expected);
                Check(probe.Output.Bytes==Limit && (extra==0 ? error==null && probe.Reported==Limit :
                    error is InvalidDataException && probe.Reported==0),"virtual 6 GiB limit",index++);
            }

            foreach (int fragment in new[]{1,2,3,16,131072})
            {
                foreach (long expected in new long[]{-1,2,15})
                foreach (int size in new[]{0,1})
                {
                    var p=new Probe(size,fragment) { Tick=151 };
                    Check(p.Run(expected) is InvalidDataException && p.Reported==0,"missing MZ prefix",index++);
                }
                foreach (int bad in new[]{0,1})
                {
                    var p=new Probe(16,fragment);
                    p.Input.Data[bad]=0;
                    Check(p.Run(-1) is InvalidDataException && p.Output.Bytes<=bad,"wrong signature byte",index++);
                }
                foreach (int declared in new[]{2,8,15,17,300000})
                {
                    var p=new Probe(16,fragment) { Tick=200 };
                    Check(p.Run(declared) is InvalidDataException && p.Output.Bytes<=declared &&
                        p.Reported<declared,"mismatched content length",index++);
                }
            }

            foreach (long declared in new[]{Int64.MinValue,-2,0,1,Limit+1,Int64.MaxValue})
            {
                var p=new Probe(16,4);
                Check(p.Run(declared) is InvalidDataException && p.Input.Reads==0 && p.Reports==0,"invalid size",index++);
            }
            foreach (int tick in new[]{0,149,150,151})
            {
                var p=new Probe(8,2) {Tick=tick};
                int reports=tick==0 ? 2 : tick==149 ? 3 : 5;
                Check(p.Run(8)==null && p.Reports==reports,"progress throttle",tick);
            }
            var plain=new Source(17,1);
            var sink=new Destination();
            PackageDownload.CopyBody(plain,sink,-1,null,CancellationToken.None);
            Check(sink.Bytes==17 && plain.Eof,"optional progress",0);
        }

        void Interruptions()
        {
            // Four data blocks and one EOF read. Faults never require a real timeout.
            for (int step=1;step<=5;step++)
            {
                foreach (Exception error in new Exception[]{new IOException("disconnect"),
                    new WebException("read timeout",WebExceptionStatus.Timeout),new TimeoutException("stalled read")})
                {
                    var p=new Probe(32,8) { Tick=150 };
                    p.Input.OnRead=n=>{if (n==step) throw error;};
                    Check(Object.ReferenceEquals(p.Run(32),error) && p.Output.Writes==step-1 &&
                        p.Input.Reads==step && p.Reported<32,"interrupted read",step);
                }
                if (step==5) continue;
                foreach (bool after in new[]{true,false})
                {
                    var p=new Probe(32,8) { Tick=150 };
                    var error=new IOException("disk full");
                    Action<int> fail=n=>{if (n==step) throw error;};
                    if (after) p.Output.AfterWrite=fail;
                    else p.Output.BeforeWrite=fail;
                    Check(Object.ReferenceEquals(p.Run(32),error) && p.Input.Reads==step &&
                        p.Output.Bytes==(step-(after?0:1))*8 && p.Reported==(step-1)*8,"write failed",step);
                }
            }

            for (int mode=0;mode<4;mode++)
            for (int step=0;step<=5;step++)
            using (var cts=new CancellationTokenSource())
            {
                if ((step==0 && mode!=0) || (step==5 && mode>1)) continue;
                var p=new Probe(32,8) { Tick=150 };
                int writes=step;
                if (step==0) cts.Cancel();
                else if (mode==0) { p.Input.OnRead=n=>{if (n==step) cts.Cancel();}; writes=step-1; }
                else if (mode==1) { p.OnProgress=n=>{if (n==(step-1)*8) cts.Cancel();}; writes=step-1; }
                else if (mode==2) p.Output.AfterWrite=n=>{if (n==step) cts.Cancel();};
                else p.Output.BeforeWrite=n=>{if (n==step) cts.Cancel();};
                var failure=p.Run(32,cts.Token) as OperationCanceledException;
                Check(failure!=null && failure.CancellationToken==cts.Token && p.Output.Writes==writes &&
                    (mode==1 || p.Reported<32) && (step!=0 || p.Reports==0),"cancellation "+mode,step);
            }
        }

        void Headers()
        {
            int item=0;
            foreach (int status in new[]{0,100,200,201,204,205,206,300,304,401,404,429,500,503})
            foreach (string encoding in new[]{null,"","identity","IDENTITY","gzip","br","deflate","identity,gzip"})
            foreach (long length in new long[]{Int64.MinValue,-2,-1,0,1,2,255,1048576,Limit,Limit+1,Int64.MaxValue})
            {
                bool full=status==200 && (String.IsNullOrEmpty(encoding) || encoding.ToLowerInvariant()=="identity");
                bool valid=full && (length==-1 || length>=2 && length<=Limit);
                int calls=0;
                bool accepted=true;
                try { PackageDownload.ValidateResponse(status,encoding,length,()=>{++calls;return length;}); }
                catch (InvalidDataException) { accepted=false; }
                Check(accepted==valid && calls==(valid && length>0 ? 1 : 0),"response status, encoding and length",item++);
            }
            foreach (long size in new long[]{2,1048575,1048576,1048577,Limit})
            {
                IOException failure=null;
                try { PackageDownload.ValidateResponse(200,null,size,()=>size-1); }
                catch (IOException ex) { failure=ex; }
                Check(failure!=null && failure.Message.Contains(" "+Math.Ceiling(size/1048576.0)+" МБ"),"disk space",item++);
            }
        }

        void Redirects()
        {
            const string address="https://download.nvidia.com/drivers/driver.exe";
            var origin=new Uri(address);
            int item=0;
            foreach (int status in new[]{301,302,303,307,308})
            {
                var current=origin;
                for (int step=0;step<5;step++)
                {
                    string next=PackageDownload.RedirectAddress("NVIDIA",current,status,"?download="+step,step);
                    Check(next==address+"?download="+step,"same installer redirect",item++);
                    current=new Uri(next);
                }
                string alt="https://us.download.nvidia.com/drivers/driver.exe";
                Check(PackageDownload.RedirectAddress("NVIDIA",origin,status,alt,0)==alt,"approved mirror",item++);
                foreach (var location in new[]{null,""," ","?"+new string('x',8192),"other.exe","/driver.exe",
                    "https://drivers.amd.com/drivers/driver.exe","https://example.invalid/drivers/driver.exe",
                    "http://download.nvidia.com/drivers/driver.exe","/drivers/driver.exe#fragment"})
                {
                    bool refused=false;
                    try { PackageDownload.RedirectAddress("NVIDIA",origin,status,location,0); }
                    catch (InvalidDataException) { refused=true; }
                    Check(refused,"refused redirect",item++);
                }
                bool limited=false;
                try { PackageDownload.RedirectAddress("NVIDIA",current,status,address,5); }
                catch (InvalidDataException) { limited=true; }
                Check(limited,"redirect cap",item++);
            }
            foreach (int status in new[]{200,206,300,304,305,306,400,500})
                Check(PackageDownload.RedirectAddress("NVIDIA",origin,status,address,5)==null,"not a redirect",status);
        }

        public static int Run()
        {
            var suite=new TransferFaultChecks();
            suite.Bodies();
            suite.Interruptions();
            suite.Headers();
            suite.Redirects();
            return suite.passed;
        }
    }
}
