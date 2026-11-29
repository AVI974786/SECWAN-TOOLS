using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Enumeration;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NodePilot.App;

internal static partial class RemoteImport
{
    private const string PuttySessions = @"Software\SimonTatham\PuTTY\Sessions";

    public static ImportBatch ReadLocalPutty()
    {
        var batch = new ImportBatch([], []);
        var reader = new ImportReader(batch, "PuTTY · ce PC");
        try
        {
            using var local = Registry.CurrentUser.OpenSubKey(PuttySessions);
            if (local is not null)
                foreach (var key in local.GetSubKeyNames())
                {
                    using var entry = local.OpenSubKey(key);
                    if (entry is null) continue;
                    reader.PuttyEntry(key, entry.GetValue("Protocol") as string, entry.GetValue("HostName") as string,
                        Convert.ToString(entry.GetValue("PortNumber"), CultureInfo.InvariantCulture),
                        entry.GetValue("UserName") as string, entry.GetValue("PublicKeyFile") as string,
                        Convert.ToString(entry.GetValue("ProxyMethod"), CultureInfo.InvariantCulture));
                }
            reader.Complete();
        }
        catch (Exception error) when (error is System.IO.IOException or System.Security.SecurityException or UnauthorizedAccessException)
        {
            batch.Notes.Add(new("PuTTY · ce PC", "Impossible de lire les sessions de ce compte Windows."));
        }
        return batch;
    }

    private sealed partial class ImportReader
    {
        private static readonly Regex ConfigWord = new("""(?:[^ \t"#]+|"(?:\\.|[^"\\])*")+""", RegexOptions.NonBacktracking);
        private static readonly Regex Setting = new("""^"(?<name>[^"]+)"=(?:"(?<text>.*)"|dword:(?<hex>[0-9a-fA-F]{1,8}))$""", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

        public void Putty(string text)
        {
            const string root = @"[HKEY_CURRENT_USER\" + PuttySessions + @"\";
            string? session = null;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in Lines(text))
            {
                if (line.StartsWith('['))
                {
                    Flush();
                    session = line.StartsWith(root, StringComparison.OrdinalIgnoreCase) && line.EndsWith(']')
                        ? line[root.Length..^1] : null;
                    continue;
                }
                if (session is null) continue;
                var match = Setting.Match(line);
                if (!match.Success) continue;
                var name = match.Groups["name"].Value;
                if (name is not ("Protocol" or "HostName" or "PortNumber" or "UserName" or "PublicKeyFile" or "ProxyMethod")) continue;
                fields[name] = match.Groups["hex"].Success
                    ? uint.Parse(match.Groups["hex"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
                    : match.Groups["text"].Value.Replace("\\\"", "\"").Replace(@"\\", @"\");
            }
            Flush();

            void Flush()
            {
                if (session is not null)
                    PuttyEntry(session, fields.GetValueOrDefault("Protocol"), fields.GetValueOrDefault("HostName"),
                        fields.GetValueOrDefault("PortNumber"), fields.GetValueOrDefault("UserName"),
                        fields.GetValueOrDefault("PublicKeyFile"), fields.GetValueOrDefault("ProxyMethod"));
                fields.Clear();
            }
        }

        public void PuttyEntry(string session, string? type, string? address, string? port, string? user, string? key, string? proxy)
        {
            var name = Uri.UnescapeDataString(session);
            if (name.Equals("Default Settings", StringComparison.OrdinalIgnoreCase)) return;
            alternativeSettings |= !string.IsNullOrWhiteSpace(key) || (!string.IsNullOrWhiteSpace(proxy) && proxy != "0");
            Add(name, type ?? "SSH", address, port, user, "PuTTY");
        }

        public void OpenSsh(string text)
        {
            var stanzas = new List<SshSection> { new([], new(StringComparer.OrdinalIgnoreCase)) };
            SshSection? active = stanzas[0];
            var seenKeyword = false;
            foreach (var line in Lines(text))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var end = line.IndexOfAny([' ', '\t', '=']);
                if (end < 0) continue;
                var key = line[..end].ToLowerInvariant();
                var input = StripComment(line[(end + 1)..].TrimStart(' ', '\t', '='));
                var values = ConfigWord.Matches(input)
                    .Select(match => match.Value.Replace("\"", "")).ToArray();
                if (values.Length == 0) continue;
                if (key == "host")
                {
                    if (stanzas.Count == 2001) throw new FormatException("Plus de 2 000 blocs Host. Scinde cette configuration avant l’import.");
                    active = new SshSection(values, new(StringComparer.OrdinalIgnoreCase));
                    stanzas.Add(active);
                    seenKeyword = true;
                }
                else if (key == "match")
                {
                    active = null;
                    alternativeSettings = true;
                }
                else if (key is "include" or "proxycommand" or "identityfile" or "remotecommand")
                {
                    alternativeSettings = true;
                }
                else if (active is not null && key is "hostname" or "user" or "port" or "proxyjump")
                {
                    active.Values.TryAdd(key, values[0]);
                    seenKeyword = true;
                }
            }
            if (!seenKeyword) throw new FormatException("Configuration OpenSSH non reconnue. Sélectionne un fichier contenant des blocs Host.");
            var aliases = stanzas.SelectMany(section => section.Hosts)
                .Where(alias => alias.IndexOfAny(['*', '?', '!']) < 0).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var alias in aliases)
            {
                var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var section in stanzas)
                {
                    if (section.Hosts.Length > 0 && !Matches(section.Hosts, alias)) continue;
                    foreach (var pair in section.Values) settings.TryAdd(pair.Key, pair.Value);
                }
                var address = settings.GetValueOrDefault("hostname", alias).Replace("%h", alias).Replace("%n", alias);
                var route = settings.GetValueOrDefault("proxyjump");
                Add(alias, "SSH", address, settings.GetValueOrDefault("port"), settings.GetValueOrDefault("user"), "OpenSSH",
                    route: route == "none" ? null : route);
            }
        }

        private static bool Matches(string[] patterns, string alias)
        {
            var found = false;
            foreach (var pattern in patterns)
            {
                var excludes = pattern.StartsWith('!');
                if (!FileSystemName.MatchesSimpleExpression(excludes ? pattern[1..] : pattern, alias, ignoreCase: true)) continue;
                if (excludes) return false;
                found = true;
            }
            return found;
        }

        private static string StripComment(string value)
        {
            var quoted = false;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length && value[i + 1] == '"') { i++; continue; }
                if (value[i] == '"') quoted = !quoted;
                if (value[i] == '#' && !quoted) return value[..i];
            }
            return value;
        }

        private sealed record SshSection(string[] Hosts, Dictionary<string, string> Values);
    }
}
