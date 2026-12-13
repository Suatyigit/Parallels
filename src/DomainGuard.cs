using System;
using System.Collections.Generic;
using System.IO;

namespace ParallelsApp
{
    public static class DomainGuard
    {
        private static readonly string[][] TrustedDomainFamilies = new string[][]
        {
            new string[] { "wikipedia.org", "wikimedia.org", "wiktionary.org", "wikidata.org", "wikibooks.org" },
            new string[] { "github.com", "githubusercontent.com", "githubassets.com" },
            new string[] { "gitlab.com", "gitlab-static.net" },
            new string[] { "microsoft.com", "windowsupdate.com", "s-microsoft.com", "visualstudio.com", "azureedge.net", "msecnd.net", "office.com", "live.com", "dotnet.microsoft.com" },
            new string[] { "google.com", "googleapis.com", "googleusercontent.com", "gstatic.com", "gvt1.com", "android.com" },
            new string[] { "youtube.com", "youtu.be", "googlevideo.com", "ytimg.com" },
            new string[] { "mozilla.org", "mozilla.net", "firefox.com" },
            new string[] { "sourceforge.net", "sf.net" },
            new string[] { "python.org", "pythonhosted.org" },
            new string[] { "videolan.org" },
            new string[] { "7-zip.org" },
            new string[] { "nodejs.org" },
            new string[] { "jetbrains.com", "jetbrains.space" },
            new string[] { "steampowered.com", "steamstatic.com", "akamaihd.net" },
            new string[] { "epicgames.com", "unrealengine.com" },
            new string[] { "apple.com", "mzstatic.com", "icloud.com" }
        };

        private static readonly HashSet<string> MultiPartTlds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "com.tr", "org.tr", "net.tr", "gov.tr", "edu.tr", "bel.tr", "k12.tr",
            "co.uk", "org.uk", "ac.uk", "gov.uk",
            "com.au", "co.jp", "co.kr", "com.br", "co.in", "com.cn"
        };

        private static readonly HashSet<string> BinaryExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".img",
            ".pdf", ".apk", ".dmg", ".pkg", ".deb", ".rpm", ".mp4", ".mkv", ".mp3",
            ".wav", ".flac", ".avi", ".mov", ".docx", ".xlsx", ".pptx", ".bin", ".dll"
        };

        public static GuardCheckResult Analyze(
            string sourcePageUrl,
            string referrerUrl,
            string originalDownloadUrl,
            string finalDownloadUrl,
            string contentType,
            string fileName)
        {
            string sourceUrlToUse = !string.IsNullOrWhiteSpace(sourcePageUrl) ? sourcePageUrl : referrerUrl;
            string targetUrlToUse = !string.IsNullOrWhiteSpace(finalDownloadUrl) ? finalDownloadUrl : originalDownloadUrl;

            string sourceHost = FormatUtils.ExtractHost(sourceUrlToUse);
            string origHost = FormatUtils.ExtractHost(originalDownloadUrl);
            string targetHost = FormatUtils.ExtractHost(targetUrlToUse);

            if (string.IsNullOrEmpty(targetHost))
            {
                targetHost = origHost;
            }

            GuardCheckResult result = new GuardCheckResult();
            result.SourceHost = string.IsNullOrEmpty(sourceHost) ? "Doğrudan Bağlantı" : sourceHost;
            result.TargetHost = string.IsNullOrEmpty(targetHost) ? "Bilinmiyor" : targetHost;

            // 1. Check if server returned an HTML webpage instead of an expected binary/archive file
            string ext = "";
            if (!string.IsNullOrEmpty(fileName))
            {
                try { ext = Path.GetExtension(fileName); } catch { }
            }
            if (!string.IsNullOrEmpty(contentType) &&
                contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0 &&
                !string.IsNullOrEmpty(ext) &&
                BinaryExtensions.Contains(ext))
            {
                result.Level = GuardLevel.Warning;
                result.Title = "DİKKAT: Dosya Yerine Web Sayfası Algılandı";
                result.Message = string.Format(
                    "İstenen dosya '{0}' uzantılı, ancak '{1}' sunucusu bir HTML web sayfası döndürüyor. Bu bağlantı reklam, giriş sayfası veya hatalı yönlendirme olabilir.",
                    ext,
                    result.TargetHost);
                return result;
            }

            // 2. If user came from a source webpage, compare source domain vs actual download server domain
            if (!string.IsNullOrEmpty(sourceHost) && !string.IsNullOrEmpty(targetHost))
            {
                if (AreDomainsRelated(sourceHost, targetHost))
                {
                    result.Level = GuardLevel.Safe;
                    result.Title = "Kaynak ve İndirme Sunucusu Uyumlu";
                    result.Message = string.Format(
                        "Bulunduğunuz site ({0}) ile indirme sunucusu ({1}) birbiriyle uyumlu.",
                        sourceHost,
                        targetHost);
                    return result;
                }

                string sourceBase = GetBaseDomain(sourceHost);
                string targetBase = GetBaseDomain(targetHost);

                result.Level = GuardLevel.Warning;
                result.Title = "DİKKAT: Farklı Sunucudan İndirme Algılandı";
                result.Message = string.Format(
                    "Bulunduğunuz sayfa '{0}', fakat dosya '{1}' sunucusundan indiriliyor. Yanlış bir dosyayı farklı bir kaynaktan indirmediğinizden emin olun.",
                    sourceBase,
                    targetBase);
                return result;
            }

            // 3. Direct URL paste: check if original URL redirected to a completely different domain
            if (!string.IsNullOrEmpty(origHost) && !string.IsNullOrEmpty(targetHost) && !AreDomainsRelated(origHost, targetHost))
            {
                result.Level = GuardLevel.Notice;
                result.Title = "Yönlendirme Bilgilendirmesi";
                result.Message = string.Format(
                    "Girilen adres ({0}), dosyayı '{1}' sunucusuna yönlendirdi. Sunucu adresini onaylıyorsanız başlatabilirsiniz.",
                    GetBaseDomain(origHost),
                    GetBaseDomain(targetHost));
                return result;
            }

            result.Level = GuardLevel.Safe;
            result.Title = "Doğrudan İndirme Sunucusu Doğrulandı";
            result.Message = string.Format("Dosya doğrudan '{0}' sunucusundan indirilecek.", result.TargetHost);
            return result;
        }

        public static bool AreDomainsRelated(string hostA, string hostB)
        {
            if (string.IsNullOrEmpty(hostA) || string.IsNullOrEmpty(hostB)) return false;
            if (string.Equals(hostA, hostB, StringComparison.OrdinalIgnoreCase)) return true;

            string baseA = GetBaseDomain(hostA);
            string baseB = GetBaseDomain(hostB);
            if (string.Equals(baseA, baseB, StringComparison.OrdinalIgnoreCase)) return true;

            for (int i = 0; i < TrustedDomainFamilies.Length; i++)
            {
                string[] family = TrustedDomainFamilies[i];
                bool hasA = false;
                bool hasB = false;
                for (int j = 0; j < family.Length; j++)
                {
                    if (DomainMatches(hostA, baseA, family[j])) hasA = true;
                    if (DomainMatches(hostB, baseB, family[j])) hasB = true;
                }
                if (hasA && hasB) return true;
            }

            return false;
        }

        private static bool DomainMatches(string fullHost, string baseDomain, string pattern)
        {
            if (string.Equals(baseDomain, pattern, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(fullHost, pattern, StringComparison.OrdinalIgnoreCase)) return true;
            if (fullHost.EndsWith("." + pattern, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string GetBaseDomain(string host)
        {
            if (string.IsNullOrEmpty(host)) return "";
            string clean = host.Trim().Trim('.').ToLowerInvariant();
            string[] parts = clean.Split('.');
            if (parts.Length <= 2) return clean;

            string lastTwo = parts[parts.Length - 2] + "." + parts[parts.Length - 1];
            if (MultiPartTlds.Contains(lastTwo) && parts.Length >= 3)
            {
                return parts[parts.Length - 3] + "." + lastTwo;
            }
            return lastTwo;
        }
    }
}
