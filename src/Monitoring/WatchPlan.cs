using System;
using System.Collections.Generic;
using System.Linq;

namespace DriverScope
{

    internal sealed class WatchPlan
    {
        const int Capacity=512;
        readonly List<string> known;
        DateTime lastObservedUtc;
        internal DateTime DueUtc { get; private set; }
        internal int Hours { get; private set; }
        internal WatchPlan(int hours, DateTime now, IEnumerable<string> history)
        {
            known=history.Where(s=>s!=null && s.Length==64 && s.All(Uri.IsHexDigit)).Select(s=>s.ToUpperInvariant())
                .Distinct().Take(Capacity).ToList();
            Hours=hours;
            lastObservedUtc=DueUtc=now;
        }
        internal bool Due(DateTime now, bool busy)
        {
            // Preserve the remaining interval when the system clock is corrected
            // backwards. Forward jumps still trigger a single catch-up after sleep.
            if (now<lastObservedUtc)
                DueUtc=now+(DueUtc>lastObservedUtc ? DueUtc-lastObservedUtc : TimeSpan.Zero);
            lastObservedUtc=now;
            return Hours>0 && !busy && now>=DueUtc;
        }
        internal void Complete(DateTime now, bool success)
        {
            lastObservedUtc=now;
            DueUtc=success ? now.AddHours(Hours) : now.AddMinutes(30);
        }
        internal string[] History { get { return known.ToArray(); } }
        internal int CatalogChanges { get; private set; }
        internal bool HasWindows { get; private set; }

        static bool IsOffer(BatchEntry e)
        {
            if (e.Windows==null) return e.Available;
            return e.Windows.Allowed && !e.Windows.CompatibleOnly &&
                e.Windows.Offer.Id!=Guid.Empty && e.Windows.Offer.Revision>0;
        }

        static string ReleaseId(BatchEntry e)
        {
            return e.Windows!=null
                ? BatchEntry.Hash(new[]{"W",e.Windows.Offer.Id.ToString("D"),e.Windows.Offer.Revision.ToString(),e.Windows.Offer.Version})
                : BatchEntry.Hash(new[]{"V",e.Vendor.Brand,e.Vendor.Kind,e.Vendor.Title,e.Vendor.Version,
                    e.Vendor.NativeVersion,e.Vendor.NativeChoices,e.Vendor.SHA256});
        }

        internal int Record(IEnumerable<BatchEntry> entries)
        {
            // The Windows GUID/revision or the vendor package version identifies a release.
            // Neither an expiring URL nor an incidental change of local inventory is a new release.
            var list=entries.ToList();
            // The release set is unordered. At capacity, changing the order of identical
            // responses must not displace identifiers and cause duplicate notifications.
            var offers=list.Where(IsOffer).Select(e=>new { Id=ReleaseId(e), Windows=e.Windows!=null })
                .GroupBy(e=>e.Id).Select(g=>g.First()).OrderBy(e=>e.Id,StringComparer.Ordinal).Take(Capacity).ToArray();
            var ids=offers.Select(o=>o.Id).ToList();
            var previous=new HashSet<string>(known,StringComparer.Ordinal);
            var freshOffers=offers.Where(o=>!previous.Contains(o.Id)).ToArray();
            int fresh=freshOffers.Length;
            bool newWindows=freshOffers.Any(o=>o.Windows);
            CatalogChanges=0;
            // Learn a baseline for catalog-only packages. Never store or announce a
            // group without its corresponding revision, even in the final slot.
            var groups=list.Where(e=>e.Vendor!=null && !e.Available)
                .Select(e=>e.Vendor).Where(v=>v.Package && v.HasLink && !String.IsNullOrWhiteSpace(v.Version))
                .GroupBy(v=>BatchEntry.Hash(new[]{"catalog",v.Brand,v.Category,v.DeviceId,v.Kind}))
                .OrderBy(g=>g.Key,StringComparer.Ordinal);
            foreach (var group in groups)
            {
                if (ids.Count+2>Capacity) break;
                ids.Add(group.Key);
                var revisions=group.Select(v=>BatchEntry.Hash(new[]{group.Key,v.Version,v.Date})).Distinct()
                    .OrderBy(id=>id,StringComparer.Ordinal).Take(Capacity-ids.Count).ToArray();
                if (previous.Contains(group.Key)) CatalogChanges+=revisions.Count(id=>!previous.Contains(id));
                ids.AddRange(revisions);
            }
            // Keep unavailable sources oldest first. Evict from the front so a catalog
            // marker (also in older saved histories) never outlives its following revisions.
            if (fresh>0 || CatalogChanges>0) HasWindows=newWindows;
            var current=new HashSet<string>(ids,StringComparer.Ordinal);
            known.RemoveAll(current.Contains);
            int overflow=known.Count+ids.Count-Capacity;
            if (overflow>0) known.RemoveRange(0,overflow);
            known.AddRange(ids);
            return fresh;
        }
    }
}
