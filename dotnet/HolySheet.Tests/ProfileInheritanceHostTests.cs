using System.Text.Json.Nodes;
using HolySheet.Desktop.Host;

namespace HolySheet.Tests;

public sealed class ProfileInheritanceHostTests
{
    private static JsonObject Reference(string scope, string? name = null) => name == null ? new() { ["scope"] = scope } : new() { ["scope"] = scope, ["name"] = name };
    private static JsonObject Item(JsonObject state, string key) => state["profiles"]!["items"]!.AsArray().Select(item => item!.AsObject()).Single(item => item["key"]!.GetValue<string>() == key);

    [Fact]
    public async Task Rpc_edits_save_only_overrides_and_rename_and_detach_preserve_the_tree()
    {
        using var temp = new TempDir();
        var server = new RpcServer(new StringReader(""), new StringWriter());
        async Task<JsonObject> Call(string method, JsonObject args) => (await server.DispatchAsync(method, args))!.AsObject();
        await Call("project.init", new() { ["dir"] = temp.Path, ["sample"] = true });
        await Call("profile.inherit", new() { ["name"] = "Dev", ["parent"] = Reference("default") });
        JsonObject state = await Call("profile.inherit", new() { ["name"] = "Mine", ["local"] = true, ["parent"] = Reference("shared", "Dev") });
        Assert.True(Item(state, "local:Mine")["inherited"]!.GetValue<bool>());
        Assert.Empty(Item(state, "local:Mine")["overrides"]!.AsArray());
        state = await Call("profile.override", new() { ["name"] = "local:Mine", ["path"] = "output/data", ["enabled"] = true });
        JsonObject edited = Item(state, "local:Mine")["config"]!.DeepClone().AsObject();
        edited["output"]!["data"] = "MineData";
        await Call("profile.save", new() { ["name"] = "local:Mine", ["config"] = edited });
        string path = Path.Combine(temp.Path, ".holysheet/local/profiles.json");
        JsonObject raw = JsonNode.Parse(File.ReadAllText(path))!["profiles"]!["Mine"]!.AsObject();
        Assert.Equal(new[] { "inherits", "output" }, raw.Select(member => member.Key));
        Assert.Equal(new[] { "data" }, raw["output"]!.AsObject().Select(member => member.Key));
        await Assert.ThrowsAsync<RpcException>(() => Call("profile.remove", new() { ["name"] = "shared:Dev" }));
        state = await Call("profile.rename", new() { ["name"] = "shared:Dev", ["to"] = "Team" });
        Assert.Equal("Team", Item(state, "local:Mine")["parent"]!["name"]!.GetValue<string>());
        state = await Call("profile.parent", new() { ["name"] = "local:Mine", ["parent"] = null });
        Assert.False(Item(state, "local:Mine")["inherited"]!.GetValue<bool>());
        Assert.Equal("MineData", Item(state, "local:Mine")["config"]!["output"]!["data"]!.GetValue<string>());
        await Call("profile.remove", new() { ["name"] = "shared:Team" });
    }

    [Fact]
    public async Task Source_ids_are_saved_in_the_owner_and_invalid_parent_payloads_cannot_detach()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "holysheet.json");
        File.WriteAllText(path, """{"sources":[{"type":"google","spreadsheetId":"original","auth":{"type":"apiKey","apiKeyEnv":"TEAM_KEY"}}]}""");
        var server = new RpcServer(new StringReader(""), new StringWriter());
        async Task<JsonObject> Call(string method, JsonObject args) => (await server.DispatchAsync(method, args))!.AsObject();
        await Call("project.open", new() { ["path"] = path });
        await Call("profile.inherit", new() { ["name"] = "Mine", ["local"] = true, ["parent"] = Reference("default") });
        JsonObject state = await Call("profile.override", new() { ["name"] = "local:Mine", ["path"] = "sources/0/spreadsheetId", ["enabled"] = true });
        string id = JsonNode.Parse(File.ReadAllText(path))!["sources"]![0]!["id"]!.GetValue<string>();
        Assert.NotEmpty(id);
        var edited = Item(state, "local:Mine")["config"]!.DeepClone().AsObject();
        edited["sources"]![0]!["spreadsheetId"] = "copy";
        state = await Call("profile.save", new() { ["name"] = "local:Mine", ["config"] = edited });
        Assert.Equal("TEAM_KEY", Item(state, "local:Mine")["config"]!["sources"]![0]!["auth"]!["apiKeyEnv"]!.GetValue<string>());
        string localPath = Path.Combine(temp.Path, ".holysheet/local/profiles.json");
        string saved = File.ReadAllText(localPath);
        Assert.Equal("copy", JsonNode.Parse(saved)!["profiles"]!["Mine"]!["sourceOverrides"]![id]!["spreadsheetId"]!.GetValue<string>());
        await Assert.ThrowsAsync<RpcException>(() => Call("profile.parent", new() { ["name"] = "local:Mine", ["parent"] = "typo" }));
        Assert.Equal(saved, File.ReadAllText(localPath));
    }
}
