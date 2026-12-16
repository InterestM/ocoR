// 把 MLTD 新增或变更的文本同步到 ParaTranz（源文件 CSV）：gtx 文本表、THEATER TALK PARTY☆ 的对话、歌词。
// 资源 index、下载和解析由 Roco（https://github.com/CrackTC/Roco）完成，这里决定处理哪些包、上传 ParaTranz、记录 manifest。
//
// 用法：dotnet run SyncParatranz.cs -- [--dry-run] [--init-from-current] [--repair-missing]
// 环境变量：PARATRANZ_TOKEN、PARATRANZ_PROJECT_ID；ROCO 为 Roco 可执行文件（默认 PATH 上的 Roco）。
//
// - gtx（*.gtx.unity3d）和 TALK PARTY（event_unit_talk_<id>.unity3d）：bundle 的 hash/size 和 state/manifest.json 记的不一样就
//   下载、转换，ParaTranz 上没有这个文件就新建，有就只更新原文（不动译文）；Roco 报告的文本 hash 和 manifest 记的一样时不重新上传。
// - 歌词（scrobj_*.unity3d）：ParaTranz 上还没有 <包名>_lyrics.gtx.csv 的才下载、转换、新建，已有的不动。
// - --dry-run 只打印要处理的包；--init-from-current 把当前 index 记成已同步（不下载不上传）；
//   --repair-missing 补传 manifest 记着、但 ParaTranz 上没有的文件。

using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

string[] flags = ["--dry-run", "--init-from-current", "--repair-missing"];
if (args.Except(flags).Any())
{
    Console.WriteLine("用法：dotnet run SyncParatranz.cs -- [--dry-run] [--init-from-current] [--repair-missing]");
    return 2;
}

var dryRun = args.Contains("--dry-run");
var token = Environment.GetEnvironmentVariable("PARATRANZ_TOKEN");
var projectId = Environment.GetEnvironmentVariable("PARATRANZ_PROJECT_ID");
var roco = Environment.GetEnvironmentVariable("ROCO") is { Length: > 0 } rocoPath ? rocoPath : "Roco";

const string manifestPath = "state/manifest.json";
const string aliasesPath = "state/aliases.json";
var work = Path.GetFullPath(".work");
var downloads = Path.Combine(work, "downloads");
var csvDir = Path.Combine(work, "csv");
var indexPath = Path.Combine(work, "index.json");
Directory.CreateDirectory(work);

// 1. 最新的资源 index。Roco update-index 出错时退出码也是 0，但只在拿到 index 后才写文件：先删掉旧的，没写出来就是失败
File.Delete(indexPath);
try
{
    RunRoco(work, "update-index", "--index", indexPath);
}
catch (Win32Exception)
{
    Console.WriteLine($"无法运行 Roco（{roco}），用环境变量 ROCO 指定 Roco 可执行文件");
    return 2;
}

if (!File.Exists(indexPath))
{
    Console.WriteLine("获取资源 index 失败");
    return 2;
}

var indexJson = JsonNode.Parse(File.ReadAllText(indexPath))!;
var version = (int)indexJson["Version"]!;
var index = indexJson["Items"]!.AsObject()
    .ToDictionary(item => item.Key, item => (Hash: (string)item.Value!["Hash"]!, Size: (long)item.Value!["Size"]!));

// 2. 和 manifest 比较：gtx 和 TALK PARTY 的包，hash/size 变了（或者没记过）就要处理
var talkPattern = new Regex(@"^event_unit_talk_\d+\.unity3d\z");
bool IsText(string name) => name.Contains(".gtx", StringComparison.OrdinalIgnoreCase) || talkPattern.IsMatch(name);
var current = index.Where(item => IsText(item.Key)).ToDictionary();

var manifestItems = File.Exists(manifestPath) ? JsonNode.Parse(File.ReadAllText(manifestPath))!["items"]!.AsObject() : [];
var aliases = File.Exists(aliasesPath)
    ? JsonNode.Parse(File.ReadAllText(aliasesPath))!.AsObject().ToDictionary(alias => alias.Key, alias => (string)alias.Value!)
    : [];

if (args.Contains("--init-from-current"))
{
    var items = new JsonObject();
    foreach (var (name, item) in current)
        items[name] = ManifestEntry(item.Hash, item.Size, "");
    SaveManifest(items);
    Console.WriteLine($"manifest 已初始化：{items.Count} 个文件");
    return 0;
}

var toProcess = current
    .Where(item => manifestItems[item.Key] is not JsonObject previous
        || (string?)previous["hash"] != item.Value.Hash
        || (long?)previous["size"] != item.Value.Size)
    .Select(item => item.Key)
    .ToHashSet();
var removed = manifestItems.Select(item => item.Key).Where(name => !current.ContainsKey(name) && IsText(name)).ToList();
Console.WriteLine($"index（version {version}）共 {current.Count} 个 gtx / TALK PARTY 包，新增或变更 {toProcess.Count} 个");
if (removed.Count > 0)
    Console.WriteLine($"注意：{removed.Count} 个文件已从 index 移除（不会自动删除 ParaTranz 上的文件）");

// 3. ParaTranz 上已有的文件：决定歌词要不要新建、gtx 是新建还是更新
using var client = new HttpClient { BaseAddress = new Uri("https://paratranz.cn/api/"), Timeout = TimeSpan.FromMinutes(5) };
client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", token);
var fileMap = new Dictionary<string, int>();
if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(projectId))
{
    try
    {
        fileMap = await GetFileMap();
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
    {
        Console.WriteLine($"获取 ParaTranz 文件列表失败：{ex.Message}");
        return 2;
    }
}
else if (!dryRun)
{
    Console.WriteLine("缺少 PARATRANZ_TOKEN / PARATRANZ_PROJECT_ID，无法上传");
    return 2;
}

var lyrics = index.Keys
    .Where(name => name.Contains("scrobj_", StringComparison.OrdinalIgnoreCase) && !fileMap.ContainsKey(LyricsCsvName(name)))
    .Order(StringComparer.Ordinal)
    .ToList();
Console.WriteLine($"歌词：ParaTranz 上还没有的 {lyrics.Count} 个" + (fileMap.Count == 0 ? "（没有 token，未和网站比对）" : ""));

if (dryRun)
{
    foreach (var name in toProcess.Order(StringComparer.Ordinal).Take(50))
        Console.WriteLine($"  [待处理] {name}");
    if (toProcess.Count > 50)
        Console.WriteLine($"  ... 其余 {toProcess.Count - 50} 个");
    return 0;
}

var repair = new HashSet<string>();
if (args.Contains("--repair-missing"))
{
    foreach (var (name, _) in manifestItems)
    {
        if (fileMap.ContainsKey(ExpectedCsvName(aliases.GetValueOrDefault(name, name))))
            continue;
        if (current.ContainsKey(name))
        {
            Console.WriteLine($"  [补传] {name}");
            repair.Add(name);
            toProcess.Add(name);
        }
        else
        {
            Console.WriteLine($"  [无法补传] {name}：已不在 index 里，需要手动处理");
        }
    }
}

var texts = toProcess.Order(StringComparer.Ordinal).ToList();
if (texts.Count == 0 && lyrics.Count == 0)
{
    Console.WriteLine("没有要处理的文件");
    return 0;
}

// 4. 下载、转换（Roco 在下载目录里运行，只传文件名）
Directory.CreateDirectory(downloads);
var listPath = Path.Combine(work, "download.txt");
File.WriteAllLines(listPath, [.. texts, .. lyrics]);
RunRoco(work, "download", "@" + listPath, "--output", downloads, "--index", indexPath);
var downloaded = texts.Concat(lyrics)
    .Where(name => new FileInfo(Path.Combine(downloads, name)) is { Exists: true } file && file.Length == index[name].Size)
    .ToHashSet();

var report = new Dictionary<string, JsonNode?>();
Convert("gtx", texts.Where(name => !talkPattern.IsMatch(name)));
Convert("talk", texts.Where(name => talkPattern.IsMatch(name)));
Convert("lyrics", lyrics);

var counts = new Dictionary<string, int> { ["created"] = 0, ["updated"] = 0, ["skipped"] = 0, ["failed"] = 0 };

// 5. 歌词：新建网站上还没有的
foreach (var name in lyrics)
{
    var entry = report.GetValueOrDefault(name);
    if (entry is null || entry["Error"] is not null)
    {
        counts["failed"]++;
        Console.WriteLine($"  [失败] {name}：{FailureReason(name)}");
    }
    else if (entry["Files"]!.AsArray().Count == 0)
    {
        Console.WriteLine($"  [无歌词] {name}");
    }
    else
    {
        await UploadAndCount(Path.Combine(csvDir, (string)entry["Files"]![0]!["Name"]!), LyricsCsvName(name));
    }
}

// 6. gtx / TALK PARTY：有一个包没下载下来或转换失败就都不传，manifest 也不动，下次再试
if (texts.Count == 0)
{
    Console.WriteLine($"完成：歌词新建 {counts["created"]}，失败 {counts["failed"]}；gtx / TALK PARTY 没有要处理的包");
    return counts["failed"] > 0 ? 1 : 0;
}

var broken = texts.Where(name => report.GetValueOrDefault(name) is not { } entry || entry["Error"] is not null).ToList();
if (broken.Count > 0)
{
    foreach (var name in broken)
        Console.WriteLine($"  [失败] {name}：{FailureReason(name)}");
    Console.WriteLine($"!! {broken.Count} 个 gtx / TALK PARTY 包下载或转换失败，这次不上传它们");
    return 1;
}

foreach (var name in texts)
{
    var entry = report[name]!;
    var textHash = (string?)entry["TextHash"];
    var csvNames = entry["Files"]!.AsArray().Select(file => (string)file!["Name"]!).ToList();
    // 别名包（index 里内容相同的拼写变体）的主文件沿用别名的文件名，免得在网站上建出重复的文件
    var targets = aliases.TryGetValue(name, out var alias) && alias != name ? [ExpectedCsvName(alias), .. csvNames.Skip(1)] : csvNames;
    var previousText = manifestItems[name]?["text"]?.GetValue<string>();
    var ok = true;
    foreach (var (csvName, target) in csvNames.Zip(targets))
    {
        if (!repair.Contains(name) && fileMap.ContainsKey(target) && !string.IsNullOrEmpty(previousText) && previousText == textHash)
        {
            counts["skipped"]++;
            Console.WriteLine($"  [跳过] {target}：文本和上次上传的一样");
            continue;
        }

        ok = await UploadAndCount(Path.Combine(csvDir, csvName), target);
        if (!ok)
            break;
    }

    if (ok)
        manifestItems[name] = ManifestEntry(index[name].Hash, index[name].Size, textHash ?? "");
}

foreach (var name in removed)
    manifestItems.Remove(name);
SaveManifest(manifestItems);
Console.WriteLine($"完成：新建 {counts["created"]}，更新 {counts["updated"]}，跳过 {counts["skipped"]}，失败 {counts["failed"]}");
return counts["failed"] > 0 ? 1 : 0;

void RunRoco(string workingDirectory, params string[] arguments)
{
    using var process = Process.Start(new ProcessStartInfo(roco, arguments) { WorkingDirectory = workingDirectory })!;
    process.WaitForExit();
}

string FailureReason(string name) =>
    !downloaded.Contains(name) ? "下载失败" : report.GetValueOrDefault(name)?["Error"]?.ToString() ?? "Roco 没有给出结果";

// Roco gtx / talk / lyrics 转换下载好的包，结果按包名记到 report（Roco 没写报告时这些包都没有结果）
void Convert(string command, IEnumerable<string> names)
{
    var bundles = names.Where(downloaded.Contains).ToList();
    if (bundles.Count == 0)
        return;
    var list = Path.Combine(work, command + ".txt");
    var reportPath = Path.Combine(work, command + "_report.json");
    File.WriteAllLines(list, bundles);
    File.Delete(reportPath);
    RunRoco(downloads, command, "@" + list, "--output", csvDir, "--report", reportPath);
    var result = File.Exists(reportPath) ? JsonNode.Parse(File.ReadAllText(reportPath))!.AsObject() : [];
    foreach (var name in bundles)
        report[name] = result[name]?.DeepClone();
}

async Task<Dictionary<string, int>> GetFileMap()
{
    var map = new Dictionary<string, int>();
    foreach (var file in JsonNode.Parse(await client.GetStringAsync($"projects/{projectId}/files"))!.AsArray())
        map[Path.GetFileName((string)file!["name"]!)] = (int)file["id"]!;
    return map;
}

async Task<bool> UploadAndCount(string csvPath, string fileName)
{
    var (status, detail) = await Upload(csvPath, fileName);
    counts[status]++;
    Console.WriteLine(status switch
    {
        "created" => $"  [新建] {fileName}",
        "updated" => $"  [更新] {fileName}",
        "skipped" => $"  [跳过] {fileName}：服务器判定内容一致",
        _ => $"  [失败] {fileName}：{detail}",
    });
    return status != "failed";
}

// 网站上有这个文件就更新原文，没有就新建；失败最多试 3 次
async Task<(string Status, string Detail)> Upload(string csvPath, string fileName)
{
    var detail = "";
    for (var attempt = 1; attempt <= 3; attempt++)
    {
        var exists = fileMap.TryGetValue(fileName, out var id);
        var action = exists ? "update" : "create";
        try
        {
            var file = new ByteArrayContent(await File.ReadAllBytesAsync(csvPath));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"file\"", FileName = $"\"{fileName}\"" };
            using var form = new MultipartFormDataContent { file };
            using var response = await client.PostAsync(exists ? $"projects/{projectId}/files/{id}" : $"projects/{projectId}/files", form);
            var body = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode)
            {
                var json = ParseObject(body);
                if (!exists && json?["file"]?["id"] is JsonValue newId)
                    fileMap[fileName] = (int)newId;
                // 服务器按内容哈希判定不用更新，不算“更新成功”
                if (exists && json?["status"]?.ToString() == "hashMatched")
                    return ("skipped", "");
                return (exists ? "updated" : "created", "");
            }

            detail = $"{action} HTTP {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}";
            // 同名文件已经存在：刷新文件列表，下次改为更新
            if (!exists && response.StatusCode == HttpStatusCode.BadRequest
                && new[] { "exists", "已存在", "conflict", "重复" }.Any(body.ToLowerInvariant().Contains))
            {
                foreach (var (name, fileId) in await GetFileMap())
                    fileMap[name] = fileId;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            detail = $"{action} 请求失败: {ex.Message}";
        }

        if (attempt < 3)
            await Task.Delay(TimeSpan.FromSeconds(3 * attempt));
    }

    return ("failed", detail);
}

static JsonObject? ParseObject(string body)
{
    try
    {
        return JsonNode.Parse(body) as JsonObject;
    }
    catch (JsonException)
    {
        return null;
    }
}

static string ExpectedCsvName(string bundle) =>
    (bundle.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase) ? bundle[..^".unity3d".Length] : bundle) + ".csv";

static string LyricsCsvName(string bundle) => ExpectedCsvName(bundle)[..^".csv".Length] + "_lyrics.gtx.csv";

static JsonObject ManifestEntry(string hash, long size, string text) => new() { ["hash"] = hash, ["size"] = size, ["text"] = text };

// 写法和原来的 Python（json.dump indent=1）一样：一个空格缩进、LF、末尾没有换行，提交时只有真正变了的行进 diff
void SaveManifest(JsonObject items)
{
    var temporary = manifestPath + ".tmp";
    using (var stream = File.Create(temporary))
    using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 1,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }))
    {
        writer.WriteStartObject();
        writer.WriteNumber("version", version);
        writer.WritePropertyName("items");
        items.WriteTo(writer);
        writer.WriteEndObject();
    }

    File.Move(temporary, manifestPath, true);
}
