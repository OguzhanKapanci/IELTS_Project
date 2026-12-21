using Microsoft.AspNetCore.HttpOverrides;

namespace IELTS_Project.Services
{
    // Site bir aracının (Azure ya da Cloudflare Tunnel / Dev Tunnels) arkasındayken ziyaretçinin asıl IP'si ve
    // protokolü (https) aracının eklediği X-Forwarded-* başlıklarından okunur. Bu başlıkları ziyaretçi de
    // uydurabilir; bu yüzden hangisine ne zaman güvenileceği burada belirlenir.
    public static class ProxyHeaders
    {
        // Bu değişkeni Azure App Service kendisi tanımlar; başka yerde bulunmaz
        public static bool OnAzure(IConfiguration config) => !string.IsNullOrEmpty(config["WEBSITE_SITE_NAME"]);

        public static ForwardedHeadersOptions Options(bool onAzure)
        {
            if (!onAzure)
            {
                // Aracı bu bilgisayarda çalışır: yalnızca localhost'tan gelen başlıklara güvenilir (varsayılan)
                return new ForwardedHeadersOptions
                {
                    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
                };
            }

            // Azure aracısının sabit bir IP'si yok, ama uygulamaya onun dışında bir yoldan ulaşılamaz.
            // - ForwardLimit 1: başlığın yalnızca son değeri (Azure'un eklediği) okunur, ziyaretçinin yazdıkları atılır.
            // - X-Forwarded-Host okunmaz: Azure asıl adresi Host başlığında zaten iletir, bu başlığı ise ziyaretçi uydurabilir.
            var options = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1
            };
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            return options;
        }
    }
}
