using System.Text.Json;
using System.Text.Json.Nodes;

namespace CorsairLink.Controller;

/// <summary>A saved profile: everything (fans + lighting) or lighting only.</summary>
public sealed record ProfileInfo(string Id, string Name, string Kind, DateTime Created);

/// <summary>
/// Profiles in C:\ProgramData\FanControl.CorsairLink\profiles\*.json:
/// { name, kind: "full" | "lighting", created, fans?: fans.json, lighting: lighting.json }.
/// </summary>
public static class ProfileStore
{
    /// <summary>
    /// Adds a fan control to every full profile that does not have that channel yet; its top speed follows
    /// the profile's other fans on the same controller (so a capped profile stays capped).
    /// </summary>
    public static int AddControlToFullProfiles(System.Text.Json.Nodes.JsonObject control)
    {
        var changed = 0;
        if (!System.IO.Directory.Exists(Directory))
        {
            return 0;
        }

        var device = control["device"]?.GetValue<string>();
        var channel = control["channel"]?.GetValue<int>();
        foreach (var file in System.IO.Directory.GetFiles(Directory, "*.json"))
        {
            try
            {
                var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)) as System.Text.Json.Nodes.JsonObject;
                if (root?["kind"]?.GetValue<string>() != "full" || root["fans"] is not System.Text.Json.Nodes.JsonObject fans || fans["controls"] is not System.Text.Json.Nodes.JsonArray controls)
                {
                    continue;
                }

                if (controls.Any(c => string.Equals(c?["device"]?.GetValue<string>(), device, StringComparison.OrdinalIgnoreCase) && c?["channel"]?.GetValue<int>() == channel))
                {
                    continue;
                }

                var copy = (System.Text.Json.Nodes.JsonObject)control.DeepClone();
                var curve = copy["curve"]?.GetValue<string>();
                if (curve is not null && fans["curves"] is System.Text.Json.Nodes.JsonArray curves && !curves.Any(c => string.Equals(c?["name"]?.GetValue<string>(), curve, StringComparison.OrdinalIgnoreCase)))
                {
                    // that curve does not exist in this profile: use the one its sibling fans use
                    copy["curve"] = controls.FirstOrDefault(c => string.Equals(c?["device"]?.GetValue<string>(), device, StringComparison.OrdinalIgnoreCase) && c?["isPump"]?.GetValue<bool>() != true)?["curve"]?.GetValue<string>();
                }

                var siblingsMax = controls.Where(c => string.Equals(c?["device"]?.GetValue<string>(), device, StringComparison.OrdinalIgnoreCase) && c?["isPump"]?.GetValue<bool>() != true)
                    .Select(c => c?["maxPercent"]?.GetValue<double>() ?? 100).DefaultIfEmpty(100).Min();
                copy["maxPercent"] = Math.Min(copy["maxPercent"]?.GetValue<double>() ?? 100, siblingsMax);
                controls.Add(copy);
                File.WriteAllText(file, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                changed++;
            }
            catch
            {
                // a broken profile file is left as it is
            }
        }

        return changed;
    }

    public const string Full = "full";
    public const string LightingOnly = "lighting";

    public static string Directory => Path.Combine(AppPaths.DataDirectory, "profiles");
    private static string LightingPath => Path.Combine(AppPaths.DataDirectory, "lighting.json");

    public static List<ProfileInfo> List()
    {
        var result = new List<ProfileInfo>();
        if (!System.IO.Directory.Exists(Directory))
        {
            return result;
        }

        foreach (var file in System.IO.Directory.GetFiles(Directory, "*.json"))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
                result.Add(new ProfileInfo(
                    Path.GetFileNameWithoutExtension(file),
                    node["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(file),
                    node["kind"]?.GetValue<string>() == LightingOnly ? LightingOnly : Full,
                    node["created"]?.GetValue<DateTime>() ?? File.GetCreationTime(file)));
            }
            catch
            {
                // skip unreadable files
            }
        }

        return result.OrderBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Saves the current fans.json (full profiles) and lighting.json under a name; same name replaces.</summary>
    public static ProfileInfo Save(string name, string kind, string? fansJson)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("El perfil necesita un nombre.");
        }

        kind = kind == LightingOnly ? LightingOnly : Full;
        var lighting = File.Exists(LightingPath) ? JsonNode.Parse(File.ReadAllText(LightingPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) : new JsonObject();
        var profile = new JsonObject
        {
            ["name"] = name,
            ["kind"] = kind,
            ["created"] = DateTime.Now,
            ["lighting"] = lighting,
        };
        if (kind == Full)
        {
            profile["fans"] = JsonNode.Parse(fansJson ?? throw new ArgumentException("Falta la configuración de ventiladores."));
        }

        var id = $"{kind}-{Slug(name)}";
        System.IO.Directory.CreateDirectory(Directory);
        var path = Path.Combine(Directory, id + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, profile.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
        return new ProfileInfo(id, name, kind, DateTime.Now);
    }

    /// <summary>Reads a profile: its kind, fans.json (full only) and lighting.json.</summary>
    public static (string Kind, string? FansJson, string LightingJson) Load(string id)
    {
        var node = JsonNode.Parse(File.ReadAllText(PathOf(id)))!.AsObject();
        var kind = node["kind"]?.GetValue<string>() == LightingOnly ? LightingOnly : Full;
        return (kind, kind == Full ? node["fans"]?.ToJsonString() : null, node["lighting"]?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "{}");
    }

    /// <summary>Writes lighting.json (the controller's watcher applies it at once).</summary>
    public static void WriteLighting(string lightingJson)
    {
        System.IO.Directory.CreateDirectory(AppPaths.DataDirectory);
        var tmp = LightingPath + ".tmp";
        File.WriteAllText(tmp, lightingJson);
        File.Move(tmp, LightingPath, overwrite: true);
    }

    public static void Delete(string id) => File.Delete(PathOf(id));

    private static string PathOf(string id)
    {
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
        {
            throw new ArgumentException("Perfil no válido.");
        }

        return Path.Combine(Directory, id + ".json");
    }

    private static string Slug(string name)
    {
        var chars = name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = new string(chars).Trim('-');
        while (slug.Contains("--"))
        {
            slug = slug.Replace("--", "-");
        }

        return slug.Length == 0 ? "perfil" : slug.Length > 40 ? slug[..40] : slug;
    }
}

/// <summary>User gradients (name + up to 10 colors) in gradients.json, shared by every profile.</summary>
public static class GradientStore
{
    private static string PathOf => Path.Combine(AppPaths.DataDirectory, "gradients.json");

    public static List<(string Name, List<string> Colors)> List()
    {
        try
        {
            if (File.Exists(PathOf) && JsonNode.Parse(File.ReadAllText(PathOf)) is JsonArray items)
            {
                return items.OfType<JsonObject>()
                    .Select(o => (o["name"]?.GetValue<string>() ?? "?", o["colors"]?.AsArray().Select(c => c!.GetValue<string>()).ToList() ?? new List<string>()))
                    .Where(g => g.Item2.Count > 0)
                    .ToList();
            }
        }
        catch
        {
            // unreadable: start empty
        }

        return new List<(string, List<string>)>();
    }

    public static object ToDto() => List().Select(g => new { name = g.Name, colors = g.Colors }).ToList();

    /// <summary>Adds or replaces (same name) a gradient.</summary>
    public static void Save(string name, IReadOnlyList<string> colors)
    {
        name = name.Trim();
        if (name.Length == 0 || colors.Count == 0)
        {
            throw new ArgumentException("El degradado necesita nombre y colores.");
        }

        var list = List().Where(g => !string.Equals(g.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList();
        list.Add((name, colors.Take(10).ToList()));
        Write(list);
    }

    public static void Delete(string name) => Write(List().Where(g => !string.Equals(g.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList());

    private static void Write(List<(string Name, List<string> Colors)> list)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var array = new JsonArray(list.Select(g => (JsonNode?)new JsonObject
        {
            ["name"] = g.Name,
            ["colors"] = new JsonArray(g.Colors.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
        }).ToArray());
        var tmp = PathOf + ".tmp";
        File.WriteAllText(tmp, array.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, PathOf, overwrite: true);
    }
}
