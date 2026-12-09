using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace PersonalFinance.Api.Features.Contracts
{
    public static partial class ContractText
    {
        public const int MaxStoredLength = 400_000;

        public static string FromHtml(string html)
        {
            var text = DropBlocks().Replace(html, " ");
            text = LineBreaks().Replace(text, "\n");
            text = Tags().Replace(text, " ");
            return WebUtility.HtmlDecode(text);
        }

        public static string FromPdf(byte[] content)
        {
            try
            {
                using var document = PdfDocument.Open(content);
                var builder = new StringBuilder();
                foreach (var page in document.GetPages())
                {
                    builder.AppendLine(ContentOrderTextExtractor.GetText(page));
                    if (builder.Length > MaxStoredLength) break;
                }
                return builder.ToString();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        public static string Normalize(string text)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
                .Select(line => Spaces().Replace(line, " ").Trim());
            var normalized = BlankLines().Replace(string.Join("\n", lines), "\n\n").Trim();
            return normalized.Length > MaxStoredLength ? normalized[..MaxStoredLength] : normalized;
        }

        public static string Hash(string text) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(text).ToLowerInvariant())));

        public static bool ContainsQuote(string text, string? quote)
        {
            if (string.IsNullOrWhiteSpace(quote)) return false;
            return Flat(text).Contains(Flat(quote), StringComparison.OrdinalIgnoreCase);
        }

        public static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];

        public static (string? Domain, string? DisplayName) ParseSender(string? from)
        {
            if (string.IsNullOrWhiteSpace(from)) return (null, null);
            try
            {
                var address = new MailAddress(from);
                var display = string.IsNullOrWhiteSpace(address.DisplayName) ? null : address.DisplayName.Trim('"', ' ');
                return (address.Host.ToLowerInvariant(), display);
            }
            catch (FormatException)
            {
                return (null, from.Trim());
            }
        }

        public static IReadOnlyList<string> Domains(string? senderDomains) =>
            (senderDomains ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(domain => domain.Trim().TrimStart('@').ToLowerInvariant())
                .Where(domain => domain.Length > 0).Distinct().ToList();

        public static bool DomainMatches(string senderDomain, string contractDomain) =>
            senderDomain == contractDomain || senderDomain.EndsWith("." + contractDomain, StringComparison.Ordinal);

        private static string Flat(string value) => AnyWhitespace().Replace(value, " ").Trim();

        [GeneratedRegex(@"\s+")]
        private static partial Regex AnyWhitespace();

        [GeneratedRegex(@"<(script|style|head)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex DropBlocks();

        [GeneratedRegex(@"<(br|/p|/div|/tr|/li|/h[1-6])[^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex LineBreaks();

        [GeneratedRegex("<[^>]+>")]
        private static partial Regex Tags();

        [GeneratedRegex(@"[ \t\u00A0]+")]
        private static partial Regex Spaces();

        [GeneratedRegex(@"\n{3,}")]
        private static partial Regex BlankLines();
    }
}
