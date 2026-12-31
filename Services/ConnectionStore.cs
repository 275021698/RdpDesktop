using RdpDesktop.Models;
using System.Text.Json;

namespace RdpDesktop.Services;

/// <summary>连接记录 JSON 持久化（程序目录 connections.json，明文存储）。</summary>
public class ConnectionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _filePath;

    public ConnectionStore(string? filePath = null)
    {
        _filePath = filePath ?? DefaultPath();
    }

    // 用户目录（AppData\Roaming）：程序目录可能随版本更新/只读（Program Files）而丢失或不可写
    private static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RdpDesktop", "connections.json");

    public string FilePath => _filePath;

    public List<ConnectionProfile> Load()
    {
        if (!File.Exists(_filePath))
            return LoadLegacy();

        try
        {
            return JsonSerializer.Deserialize<List<ConnectionProfile>>(
                       File.ReadAllText(_filePath), JsonOptions)
                   ?? [];
        }
        catch (JsonException)
        {
            // 文件损坏：备份后从空列表重新开始，避免程序打不开
            try
            {
                File.Copy(_filePath, _filePath + ".bad", overwrite: true);
            }
            catch
            {
                // 备份失败不影响主流程
            }

            return [];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>老版本把连接存在程序目录，迁移到用户目录，避免升级后列表“消失”。</summary>
    private List<ConnectionProfile> LoadLegacy()
    {
        var legacyPath = Path.Combine(AppContext.BaseDirectory, "connections.json");
        if (string.Equals(legacyPath, _filePath, StringComparison.OrdinalIgnoreCase) || !File.Exists(legacyPath))
            return [];

        try
        {
            var list = JsonSerializer.Deserialize<List<ConnectionProfile>>(
                           File.ReadAllText(legacyPath), JsonOptions)
                       ?? [];
            if (list.Count > 0)
                Save(list);
            return list;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Save(IEnumerable<ConnectionProfile> profiles)
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(profiles, JsonOptions);
            File.WriteAllText(_filePath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存失败不打断操作（如磁盘满/无权限），只是本次没落盘
            _ = ex;
        }
    }
}
