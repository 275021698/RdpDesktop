namespace RdpDesktop.Models;

/// <summary>一条 RDP 连接记录。</summary>
public class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>内置图标（emoji）。</summary>
    public string Icon { get; set; } = "🖥️";

    public string Name { get; set; } = "";

    public string Host { get; set; } = "";

    public int Port { get; set; } = 3389;

    public string Username { get; set; } = "";

    public string Password { get; set; } = "";

    public string Note { get; set; } = "";

    /// <summary>列表显示用：主机:端口（如 192.168.1.10:3389）。</summary>
    public string HostDisplay => $"{Host}:{Port}";

    public ConnectionProfile Clone() => (ConnectionProfile)MemberwiseClone();
}
