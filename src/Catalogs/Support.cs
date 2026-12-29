using System.Text.RegularExpressions;

namespace DriverScope
{
    // Only fixed support pages are opened. No device ID or model is sent in the URL.
    internal static class Support
    {
        private static bool StartsWithBrand(string value, string names)
        {
            return Regex.IsMatch(value ?? "", @"^\s*\(?(?:" + names + @")\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static string ForComputer(string model, out string brand)
        {
            if (StartsWithBrand(model, "HONOR"))
            {
                brand = "HONOR";
                return "https://www.honor.com/eurasia/support/downloads/";
            }
            if (StartsWithBrand(model, "Dell|Alienware"))
            {
                brand = "Dell";
                return "https://www.dell.com/support/home/en-us?app=drivers";
            }
            if (StartsWithBrand(model, "Lenovo"))
            {
                brand = "Lenovo";
                return "https://pcsupport.lenovo.com/";
            }
            if (StartsWithBrand(model, "HP|Hewlett[ -]Packard"))
            {
                brand = "HP";
                return "https://support.hp.com/us-en/drivers";
            }
            if (StartsWithBrand(model, "ASUS|ASUSTeK"))
            {
                brand = "ASUS";
                return "https://www.asus.com/support/download-center/";
            }
            if (StartsWithBrand(model, "Acer"))
            {
                brand = "Acer";
                return "https://www.acer.com/us-en/support/drivers-and-manuals";
            }
            if (StartsWithBrand(model, "MSI|Micro[ -]Star International"))
            {
                brand = "MSI";
                return "https://www.msi.com/support/download";
            }
            brand = null;
            return null;
        }

        public static string ForDevice(string provider, string manufacturer, out string brand)
        {
            foreach (string value in new[] { manufacturer, provider })
            {
                if (StartsWithBrand(value, "Intel"))
                {
                    brand = "Intel";
                    return "https://www.intel.com/content/www/us/en/download-center/home.html";
                }
                if (StartsWithBrand(value, "AMD|Advanced Micro Devices"))
                {
                    brand = "AMD";
                    return "https://www.amd.com/en/support/download/drivers.html";
                }
                if (StartsWithBrand(value, "NVIDIA"))
                {
                    brand = "NVIDIA";
                    return "https://www.nvidia.com/en-us/drivers/";
                }
                if (StartsWithBrand(value, "Realtek"))
                {
                    brand = "Realtek";
                    return "https://www.realtek.com/Download/Index";
                }
            }
            brand = null;
            return null;
        }
    }
}
