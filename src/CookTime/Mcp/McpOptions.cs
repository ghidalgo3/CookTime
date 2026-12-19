namespace CookTime.Mcp;

public sealed class McpOptions
{
    public const string SectionName = "Mcp";
    public bool Enabled { get; init; }
    public string? Issuer { get; init; }
    public string? Certificate { get; init; }
    public McpClientOptions[] Clients { get; init; } = [];

    public McpClientOptions? FindClient(string? id) => Clients.SingleOrDefault(c => c.ClientId == id);
}

public sealed class McpClientOptions
{
    public string ClientId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string[] RedirectUris { get; init; } = [];
}
