using System;
using System.Collections.Generic;

namespace DriverScope
{
    internal static class CatalogSearch
    {
        internal static List<VendorResult> Collect(ComputerSnapshot snapshot, bool component)
        {
            var list = new List<VendorResult>();
            string brand;
            string url = Support.ForComputer(snapshot.Model,out brand);
            try
            {
                if (component) ChipCatalog.Search(snapshot,list);
                else if (brand == "HONOR") HonorCatalog.Search(snapshot,list);
                else if (url != null) LaptopCatalog.Search(snapshot,list);
            }
            catch (Exception)
            {
                list.Add(new VendorResult { Brand=component ? "Компоненты" : brand, Title="Не удалось проверить каталог",
                    Status="Каталог недоступен", Url=component ? "" : url, Detail="Сайт не ответил или изменил формат сведений о пакетах." });
            }
            return list;
        }
    }
}
