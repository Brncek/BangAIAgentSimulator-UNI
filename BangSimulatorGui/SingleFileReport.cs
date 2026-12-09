using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BangSimulatorGui;

internal static class SingleFileReport
{
    public static void Save(string sourceDirectory, string destination)
    {
        string root = Path.GetFullPath(sourceDirectory);
        string page = Path.Combine(root, "report.html");
        string html = File.ReadAllText(page);
        html = Regex.Replace(html, "src='([^']+\\.png)'", match =>
        {
            string image = Path.GetFullPath(Path.Combine(root, match.Groups[1].Value));
            if (!image.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A chart points outside the report directory.");
            return "src='data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(image)) + "'";
        });
        int closing = html.LastIndexOf("</html>", StringComparison.OrdinalIgnoreCase);
        if (closing >= 0) html = html[..closing];
        html = html.Replace("</style>", "a{color:#386641}summary{cursor:pointer;color:#386641}</style>", StringComparison.Ordinal);
        string target = Path.GetFullPath(destination);
        string staging = Path.Combine(Path.GetDirectoryName(target)!, ".bang-report-" + Guid.NewGuid().ToString("N") + ".html");
        try
        {
            using (var output = new StreamWriter(new FileStream(staging, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
            {
                output.Write(html);
                output.Write("<section><h2>Embedded data and models</h2><p>This report is a single offline file. Charts are embedded above. Use the links below to save individual data files or included models.</p><details><summary>Show embedded files</summary><ul>");
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    if (file.Equals(page, StringComparison.OrdinalIgnoreCase) || Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                    string relative = Path.GetRelativePath(root, file);
                    string mime = Path.GetExtension(file).ToLowerInvariant() switch
                    {
                        ".json" => "application/json", ".csv" => "text/csv", ".jsonl" => "application/x-ndjson",
                        ".log" or ".py" => "text/plain", _ => "application/octet-stream"
                    };
                    output.Write("<li><a download=\"");
                    output.Write(WebUtility.HtmlEncode(Path.GetFileName(file)));
                    output.Write("\" href=\"data:" + mime + ";base64,");
                    output.Write(Convert.ToBase64String(File.ReadAllBytes(file)));
                    output.Write("\">");
                    output.Write(WebUtility.HtmlEncode(relative));
                    output.Write("</a></li>");
                }
                output.Write("</ul></details></section></html>");
            }
            File.Move(staging, target, true);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
}
