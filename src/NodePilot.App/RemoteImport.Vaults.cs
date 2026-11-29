using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace NodePilot.App;

internal static partial class RemoteImport
{
    private const string RdmExportHelp = "Export Devolutions illisible ou protégé. Dans Remote Desktop Manager, exporte une sélection en XML/RDM lisible ou en CSV, sans inclure les identifiants enregistrés.";

    private sealed partial class ImportReader
    {
        public void RdmBook(string text)
        {
            var start = text.AsSpan().TrimStart();
            if (start.StartsWith("<", StringComparison.Ordinal)) XmlBook(text);
            else if (start.StartsWith("{", StringComparison.Ordinal) || start.StartsWith("[", StringComparison.Ordinal)) JsonBook(text);
            else throw new FormatException(RdmExportHelp);
        }

        public void XmlBook(string text)
        {
            using var raw = new StringReader(text);
            using var xml = XmlReader.Create(raw, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = FileLimit
            });
            var root = XDocument.Load(xml).Root!;
            if (IsNamed(root, "Connections") && (root.Name.NamespaceName.Contains("mremoteng", StringComparison.OrdinalIgnoreCase) ||
                root.Attributes().Any(a => a.Name.LocalName is "ConfVersion" or "FullFileEncryption") ||
                root.Elements().Any(e => IsNamed(e, "Node"))))
            {
                MRemote(root);
                return;
            }
            if (IsNamed(root, "RDMExport") || IsNamed(root, "ArrayOfConnection") || IsNamed(root, "Connections") || IsNamed(root, "Connection"))
            {
                var entries = IsNamed(root, "Connection") ? [root] : root.Descendants().Where(e => IsNamed(e, "Connection"));
                var count = 0;
                foreach (var entry in entries)
                {
                    AddVaultEntry(name => XmlField(entry, name), (section, name) => XmlField(
                        entry.Elements().FirstOrDefault(e => IsNamed(e, section)), name));
                    if (++count >= PreviewLimit && batch.Profiles.Count >= PreviewLimit) break;
                }
                if (count == 0 && (root.Value.Trim().Length > 0 || Flag(XmlField(root, "Encrypted"))))
                    throw new FormatException(RdmExportHelp);
                return;
            }
            throw new FormatException("Carnet XML non reconnu. Utilise un export de connexions mRemoteNG ou Devolutions.");
        }

        public void JsonBook(string text)
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
            var root = doc.RootElement;
            if (JsonProperty(root, "Version").ValueKind != JsonValueKind.Undefined && JsonProperty(root, "Profiles").ValueKind != JsonValueKind.Undefined)
            {
                NodePilot(root);
                return;
            }
            var entries = root.ValueKind == JsonValueKind.Array ? root : JsonProperty(root, "Connections");
            if (entries.ValueKind == JsonValueKind.Undefined) entries = JsonProperty(root, "Entries");
            if (entries.ValueKind == JsonValueKind.Undefined) entries = JsonProperty(root, "Sessions");
            if (entries.ValueKind != JsonValueKind.Array ||
                (entries.GetArrayLength() > 0 && !entries.EnumerateArray().Any(e =>
                    JsonField(e, "ConnectionType").Length != 0 || JsonField(e, "Protocol").Length != 0)))
                throw new FormatException("Structure JSON non reconnue. Depuis l’application d’origine, exporte les connexions en XML/RDM lisible ou en CSV.");

            foreach (var entry in entries.EnumerateArray())
                AddVaultEntry(name => JsonField(entry, name), (section, name) => JsonField(JsonProperty(entry, section), name));
        }

        private void AddVaultEntry(Func<string, string> field, Func<string, string, string> settings)
        {
            var kind = VaultProtocol(First(field("ConnectionType"), field("Protocol"), field("Type")));
            if (kind.Equals("Group", StringComparison.OrdinalIgnoreCase) ||
                kind.Equals("Folder", StringComparison.OrdinalIgnoreCase)) return;
            if (kind.Length == 0) { invalid++; return; }

            var rdp = IsRdp(kind);
            var section = rdp ? "RDP" : "Terminal";
            string[] addresses = rdp
                ? [settings(section, "FullAddress"), settings(section, "HostName"), settings(section, "Host"),
                    field("Url"), field("Address"), field("HostName"), field("Host")]
                : [settings(section, "HostName"), settings(section, "Host"), field("Address"), field("HostName"), field("Host"), field("Url")];
            var specificPort = rdp ? "RDPPort" : "SSHPort";
            var port = PreferredPort(rdp, settings(section, "HostPort"), settings(section, specificPort), settings(section, "ServerPort"),
                settings(section, "Port"), settings(section, "PortNumber"), settings(section, "ConnectionPort"), field(specificPort),
                field("HostPort"), field("ServerPort"), field("ConnectionPort"), field("PortNumber"), field("Port"));
            var user = First(field("UserName"), field("User"), settings(section, "UserName"));
            var domain = First(field("Domain"), settings(section, "Domain"));
            var folder = First(field("Group"), field("Folder"), field("Path")).Replace("\\", " / ", StringComparison.Ordinal);
            var route = rdp ? First(settings("RDP", "GatewayHostName"), field("GatewayHostName")) : field("ProxyJump");
            alternativeSettings |= settings("Terminal", "SSHGateways").Length > 0 ||
                settings(section, "CredentialConnectionID").Length > 0;
            string hostname;
            try
            {
                var (address, inlineUser) = VaultAddress(rdp, addresses);
                hostname = address;
                user = First(user, inlineUser);
            }
            catch (ArgumentException) { invalid++; return; }
            Add(field("Name"), kind, hostname, port, WithDomain(kind, domain, user), folder,
                Flag(First(field("Favorite"), field("IsFavorite"))), route: route);
        }

        private static (string Address, string User) VaultAddress(bool rdp, string[] fields)
        {
            var primary = First(fields);
            if (primary.Length == 0) return ("", "");
            var protocol = rdp ? RemoteProtocol.Rdp : RemoteProtocol.Ssh;
            var first = Parse(primary);
            if (first.Port == 0 || first.Port == RemoteAddress.DefaultPort(protocol))
            {
                foreach (var field in fields)
                {
                    if (string.IsNullOrWhiteSpace(field) || field.Trim() == primary) continue;
                    (string Host, int Port, string User) other;
                    try { other = Parse(field.Trim()); } catch (ArgumentException) { continue; }
                    if (other.Port != 0 && other.Port != RemoteAddress.DefaultPort(protocol) &&
                        string.Equals(other.Host.TrimEnd('.'), first.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
                        return (RemoteAddress.Format(first.Host, other.Port), First(first.User, other.User));
                }
            }
            return (first.Port == 0 ? first.Host : RemoteAddress.Format(first.Host, first.Port), first.User);

            (string Host, int Port, string User) Parse(string value)
            {
                if (!value.Contains("://", StringComparison.Ordinal)) return RemoteAddress.Parse(value, protocol, 0);
                if (!Uri.TryCreate(value, UriKind.Absolute, out var target) || target.Scheme != (rdp ? "rdp" : "ssh") ||
                    target.AbsolutePath is not ("" or "/") || target.Query.Length != 0 || target.Fragment.Length != 0 ||
                    target.UserInfo.Contains(':', StringComparison.Ordinal))
                    throw new ArgumentException("Adresse de connexion invalide.");
                var (host, port, _) = RemoteAddress.Parse(target.Authority, protocol, 0);
                return (host, port, target.UserInfo);
            }
        }

        private static bool IsRdp(string? type) => type?.Trim().ToLowerInvariant() is
            "rdp" or "rdpconfigured" or "remote desktop" or "bureau à distance";

        private static string VaultProtocol(string type) => type switch
        {
            "1" => "RDPConfigured",
            "77" => "SSHShell",
            _ => type
        };

        private string PreferredPort(bool rdp, params string?[] fields)
        {
            var values = fields.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim())
                .Where(s => s != "0").Distinct(StringComparer.Ordinal).ToArray();
            var standard = rdp ? "3389" : "22";
            var custom = values.Where(s => s != standard).ToArray();
            if (custom.Length > 1) conflictingPorts++;
            return custom.FirstOrDefault() ?? values.FirstOrDefault() ?? "";
        }

        private static string First(params string[] values) => values.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? "";
        private static bool IsNamed(XElement element, string name) => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);
        private static string XmlField(XElement? element, string name) => element?.Elements().FirstOrDefault(e => IsNamed(e, name))?.Value ??
            element?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";

        private static JsonElement JsonProperty(JsonElement element, string field)
        {
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject())
                    if (property.Name.Equals(field, StringComparison.OrdinalIgnoreCase)) return property.Value;
            return default;
        }

        private static string JsonField(JsonElement element, string field)
        {
            var value = JsonProperty(element, field);
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number or JsonValueKind.True => value.GetRawText(),
                _ => ""
            };
        }
    }
}
