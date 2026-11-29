using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace NodePilot.App;

internal sealed record ImportItem(RemoteProfile Profile, string Source, bool PortProvided = true);
internal sealed record ImportNote(string Source, string Message);
internal sealed record ImportBatch(List<ImportItem> Profiles, List<ImportNote> Notes);

internal static partial class RemoteImport
{
    public const string FileFilter = "Carnets de connexions|*.rdm;*.xml;*.csv;*.tsv;*.reg;*.rdp;*.mxtsessions;*.moba;*.remmina;*.json;*.config;*.txt;config" +
        "|mRemoteNG|*.xml;*.csv|Devolutions Remote Desktop Manager|*.rdm;*.xml;*.json;*.csv|PuTTY|*.reg|Bureau à distance|*.rdp|MobaXterm|*.mxtsessions;*.moba" +
        "|OpenSSH|config;*.config;*.txt|Remmina|*.remmina|CSV et TSV|*.csv;*.tsv|Carnets JSON|*.json|Tous les fichiers|*.*";
    private const int FileLimit = 8 * 1024 * 1024;
    public const int PreviewLimit = 8000;

    public static ImportBatch Read(IEnumerable<string> paths)
    {
        var result = new ImportBatch([], []);
        foreach (var path in paths)
        {
            var source = Path.GetFileName(path);
            var reader = new ImportReader(result, source);
            var before = result.Profiles.Count;
            var complete = false;
            var suffix = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                var text = ReadFile(path);
                if (string.IsNullOrWhiteSpace(text)) throw new FormatException("Fichier vide.");
                switch (suffix)
                {
                    case ".xml": reader.XmlBook(text); break;
                    case ".rdm": reader.RdmBook(text); break;
                    case ".csv":
                    case ".tsv": reader.Delimited(text); break;
                    case ".reg": reader.Putty(text); break;
                    case ".rdp": reader.Rdp(text, Path.GetFileNameWithoutExtension(path)); break;
                    case ".mxtsessions":
                    case ".moba": reader.Moba(text); break;
                    case ".remmina": reader.Remmina(text); break;
                    case ".json": reader.JsonBook(text); break;
                    case ".config":
                    case ".txt": reader.OpenSsh(text); break;
                    default:
                        if (source.Equals("config", StringComparison.OrdinalIgnoreCase)) reader.OpenSsh(text);
                        else throw new FormatException("Format de carnet non reconnu. Choisis un export XML, RDM, JSON ou CSV pris en charge.");
                        break;
                }
                reader.Complete();
                complete = true;
            }
            catch (FormatException error) { result.Notes.Add(new(source, error.Message)); }
            catch (XmlException) { result.Notes.Add(new(source, suffix == ".rdm" ? RdmExportHelp : "XML illisible. Exporte la liste de connexions en XML lisible ou CSV depuis l’application d’origine.")); }
            catch (JsonException) { result.Notes.Add(new(source, "JSON illisible. Réexporte les profils au format JSON ou CSV depuis l’application d’origine.")); }
            catch (DecoderFallbackException) { result.Notes.Add(new(source, suffix == ".rdm" ? RdmExportHelp : "Encodage illisible. Enregistre le fichier en UTF-8 ou UTF-16.")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                result.Notes.Add(new(source, "Impossible de lire ce fichier."));
            }
            finally
            {
                if (!complete && result.Profiles.Count > before)
                    result.Profiles.RemoveRange(before, result.Profiles.Count - before);
            }
        }
        return result;
    }

    public static byte[] Export(IEnumerable<RemoteProfile> profiles) => JsonSerializer.SerializeToUtf8Bytes(
        new PortableBook(1, profiles.Select(profile => new PortableProfile(profile.Name, profile.ProtocolLabel,
            profile.Target, profile.User, profile.Group, profile.Favorite, profile.Guest, profile.Route, profile.Port)).ToArray()),
        new JsonSerializerOptions { WriteIndented = true });

    private static string ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > FileLimit) throw new FormatException("Ce fichier dépasse la limite de 8 Mio.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        using var memory = new MemoryStream(bytes);
        using var text = new StreamReader(memory, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        try { return text.ReadToEnd(); }
        catch (DecoderFallbackException) when (!bytes.Contains((byte)0))
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
        }
    }

    private sealed record PortableBook(int Version, PortableProfile[] Profiles);
    private sealed record PortableProfile(string Name, string Protocol, string Address, string User, string Folder, bool Favorite, GuestLink? Guest, string? Route, int? Port);

    private sealed partial class ImportReader(ImportBatch batch, string source)
    {
        private int valid;
        private int invalid;
        private int unsupported;
        private bool truncated;
        private bool alternativeSettings;
        private int conflictingPorts;

        public void Complete()
        {
            if (invalid > 0) batch.Notes.Add(new(source, $"{invalid} entrée(s) avec une adresse, un port ou un utilisateur invalide."));
            if (unsupported > 0) batch.Notes.Add(new(source, $"{unsupported} entrée(s) avec un protocole hors SSH et RDP."));
            if (alternativeSettings) batch.Notes.Add(new(source, "Des options avancées sont présentes. Vérifie les clés, passerelles et règles locales avant de lancer les profils."));
            if (conflictingPorts > 0) batch.Notes.Add(new(source, "Des champs contiennent des ports personnalisés différents. Vérifie la colonne Port avant de valider."));
            if (truncated) batch.Notes.Add(new(source, "Limite de 8 000 profils par aperçu. Scinde ce carnet pour importer toutes ses entrées."));
            if (valid == 0 && invalid == 0 && unsupported == 0 && !truncated)
                batch.Notes.Add(new(source, "Aucun profil SSH ou RDP exploitable trouvé."));
        }

        private void Add(string? name, string? type, string? address, string? port = null, string? user = null, string? folder = null,
            bool favorite = false, GuestLink? guest = null, string? route = null)
        {
            if (batch.Profiles.Count >= PreviewLimit)
            {
                truncated = true;
                return;
            }
            var protocol = type?.Trim().ToLowerInvariant() switch
            {
                "ssh" or "ssh2" or "sshshell" or "ssh shell" or "secure shell" => RemoteProtocol.Ssh,
                "rdp" or "rdpconfigured" or "remote desktop" or "bureau à distance" => RemoteProtocol.Rdp,
                _ => (RemoteProtocol?)null
            };
            if (protocol is null)
            {
                unsupported++;
                return;
            }
            if (string.IsNullOrWhiteSpace(address))
            {
                invalid++;
                return;
            }
            try
            {
                var (host, inlinePort, inlineUser) = RemoteAddress.Parse(address, protocol.Value, defaultPort: 0);
                var effectivePort = ResolvePort(protocol.Value, inlinePort, port);
                var login = RemoteAddress.ValidateUser(string.IsNullOrWhiteSpace(user) ? inlineUser : user, protocol.Value);
                var relay = "";
                try { relay = RemoteAddress.ValidateRoute(route ?? "", protocol.Value); }
                catch (ArgumentException) { alternativeSettings = true; }
                var profile = new RemoteProfile(Guid.NewGuid(), Clean(name, 100, host), protocol.Value, host, effectivePort,
                    login, "", Clean(folder, 80), favorite, null, guest, relay);
                if (!RemoteAddress.IsValid(profile)) throw new FormatException();
                batch.Profiles.Add(new(profile, source, inlinePort != 0 || (!string.IsNullOrWhiteSpace(port) && port.Trim() != "0")));
                valid++;
            }
            catch (Exception error) when (error is ArgumentException or FormatException) { invalid++; }
        }

        private int ResolvePort(RemoteProtocol protocol, int inline, string? field)
        {
            var standard = RemoteAddress.DefaultPort(protocol);
            if (string.IsNullOrWhiteSpace(field)) return inline == 0 ? standard : inline;
            if (!int.TryParse(field.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var explicitPort) ||
                explicitPort is < 0 or > 65535)
                throw new FormatException();
            if (explicitPort == 0 || (explicitPort == standard && inline != 0)) return inline == 0 ? standard : inline;
            if (inline != 0 && inline != standard && inline != explicitPort) conflictingPorts++;
            return explicitPort;
        }

        private static string Clean(string? value, int max, string fallback = "")
        {
            var text = value?.Trim();
            if (string.IsNullOrEmpty(text)) return fallback;
            if (RemoteAddress.HasControl(text)) text = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            return text.Length <= max ? text : text[..max];
        }

        private static IEnumerable<string> Lines(string text)
        {
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line) yield return line.Trim();
        }

        private void MRemote(XElement root)
        {
            if (Flag(Value(root, "FullFileEncryption")) ||
                (root.HasElements == false && !string.IsNullOrWhiteSpace(root.Value)))
                throw new FormatException("Carnet mRemoteNG absent ou entièrement chiffré. Exporte la liste en CSV depuis mRemoteNG.");
            var work = new Stack<(XElement Element, string Group, string Protocol, string Port, string User, string Domain, int Depth)>();
            work.Push((root, "", "", "", "", "", 0));
            while (work.TryPop(out var entry))
            {
                var (element, group, protocol, port, user, domain, depth) = entry;
                if (depth > 64) throw new FormatException("Le carnet comporte plus de 64 niveaux de dossiers.");
                protocol = Inherited("Protocol", protocol);
                port = Inherited("Port", port);
                user = Inherited("Username", user);
                domain = Inherited("Domain", domain);
                if (element.Name.LocalName == "Node")
                {
                    var name = Value(element, "Name");
                    if (Value(element, "Type").Equals("Container", StringComparison.OrdinalIgnoreCase))
                    {
                        group = string.Join(" / ", new[] { group, name }.Where(part => part.Length != 0));
                    }
                    else
                    {
                        var gateway = Value(element, "RDGatewayHostname");
                        var route = Value(element, "RDGatewayUsageMethod") is "Always" or "1" ? gateway : "";
                        alternativeSettings |= (gateway.Length > 0 && route.Length == 0) ||
                            (Value(element, "PuttySession") is { Length: > 0 } putty && putty != "Default Settings");
                        Add(name, protocol, Value(element, "Hostname"), port, WithDomain(protocol, domain, user), group, route: route);
                    }
                }
                foreach (var child in element.Elements().Reverse())
                    if (child.Name.LocalName == "Node") work.Push((child, group, protocol, port, user, domain, depth + 1));

                string Inherited(string property, string parent) =>
                    Flag(Value(element, "Inherit" + property)) ? parent : Value(element, property);
            }
        }

        private static bool Flag(string value) => value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
        private static string Value(XElement element, string name) => element.Attribute(name)?.Value ?? "";

        private static string WithDomain(string? type, string? domain, string? user) =>
            type?.Trim().ToLowerInvariant() is "rdp" or "rdpconfigured" or "remote desktop" or "bureau à distance" &&
            !string.IsNullOrWhiteSpace(domain) && !string.IsNullOrWhiteSpace(user) &&
            !user.Contains('\\') && !user.Contains('@') ? $@"{domain}\{user}" : user ?? "";

        public void Delimited(string text)
        {
            string?[] hostFields = ["hostname", "host", "address", "server", "ipaddress", "hostnameipaddress"];
            foreach (var separator in new[] { ",", ";", "\t" })
            {
                using var csv = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true };
                csv.SetDelimiters(separator);
                string[]? headers;
                try { headers = csv.ReadFields()?.Select(Normalize).ToArray(); }
                catch (MalformedLineException) { continue; }
                if (headers is null || headers.Length < 2 || !hostFields.Any(field => Array.IndexOf(headers, field) >= 0)) continue;
                while (!csv.EndOfData)
                {
                    string[] fields;
                    try { fields = csv.ReadFields() ?? []; }
                    catch (MalformedLineException) { invalid++; continue; }
                    string? Pick(params string?[] aliases)
                    {
                        foreach (var alias in aliases)
                        {
                            var i = Array.IndexOf(headers, alias);
                            if (i >= 0 && i < fields.Length && !string.IsNullOrWhiteSpace(fields[i])) return fields[i];
                        }
                        return null;
                    }
                    var type = VaultProtocol(Pick("protocol", "protocoltype", "connectiontype", "type") ?? "SSH");
                    var isRdp = IsRdp(type);
                    var port = PreferredPort(isRdp, Pick(isRdp ? "rdpport" : "sshport"), Pick("hostport"),
                        Pick("serverport"), Pick("connectionport"), Pick("portnumber"), Pick("port"));
                    Add(Pick("name", "label", "session", "sessionname", "title"), type, Pick(hostFields), port,
                        WithDomain(type, Pick("domain"), Pick("username", "user", "login")),
                        Pick("folder", "foldername", "group", "path", "parent", "groupname", "panel"),
                        Flag(Pick("favorite", "favori") ?? ""), route: Pick("proxyjump", "jumphost", "bastion", "gatewayhostname", "gateway"));
                }
                return;
            }
            throw new FormatException("CSV non reconnu. Ajoute une colonne Hostname ou Address et, pour RDP, une colonne Protocol.");
        }

        private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        public void Rdp(string text, string name)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in Lines(text))
            {
                var pair = line.Split(':', 3);
                if (pair.Length == 3)
                {
                    var allowed = pair[0].ToLowerInvariant() is "full address" or "server port" or "username" or "domain" or "gatewayhostname" or "gatewayusagemethod";
                    if (allowed) fields[pair[0]] = pair[2];
                }
            }
            var gateway = fields.GetValueOrDefault("gatewayhostname", "");
            var route = fields.GetValueOrDefault("gatewayusagemethod") is null or "1" ? gateway : "";
            alternativeSettings |= gateway.Length > 0 && route.Length == 0;
            Add(name, "RDP", fields.GetValueOrDefault("full address"), fields.GetValueOrDefault("server port"),
                WithDomain("RDP", fields.GetValueOrDefault("domain"), fields.GetValueOrDefault("username")), route: route);
        }

        public void Moba(string text)
        {
            var group = "";
            var bookmarks = true; // A single-session .moba may not contain a header.
            foreach (var line in Lines(text))
            {
                if (line.StartsWith('['))
                {
                    bookmarks = line.StartsWith("[Bookmarks", StringComparison.OrdinalIgnoreCase);
                    group = "";
                    continue;
                }
                var split = line.IndexOf('=');
                if (!bookmarks || split <= 0) continue;
                var name = line[..split].Trim();
                var value = line[(split + 1)..];
                if (name.Equals("SubRep", StringComparison.OrdinalIgnoreCase))
                {
                    group = value.Replace(@"\", " / ");
                    continue;
                }
                var chunks = value.Split('#', 4);
                if (chunks.Length < 3) continue;
                var fields = chunks[2].Split('%');
                if (fields.Length < 4) { invalid++; continue; }
                var type = fields[0] switch { "0" => "SSH", "4" => "RDP", _ => "" };
                var route = "";
                if (type == "SSH" && fields.Length > 8 && fields[8].Length != 0)
                {
                    var jumpPort = fields.Length > 9 && fields[9].Length != 0 ? ":" + fields[9] : "";
                    var jumpUser = fields.Length > 10 && fields[10].Length != 0 ? fields[10] + "@" : "";
                    route = jumpUser + fields[8] + jumpPort;
                    if (route.Contains("__PIPE__", StringComparison.Ordinal))
                    {
                        route = "";
                        alternativeSettings = true;
                    }
                }
                var user = fields[3] == "<default>" ? "" : fields[3];
                Add(name, type, fields[1], fields[2], user, group, route: route);
            }
        }

        private void NodePilot(JsonElement archive)
        {
            var book = archive.Deserialize<PortableBook>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (book is not { Version: 1, Profiles: not null }) throw new FormatException("Version de l’archive NodePilot non reconnue.");
            foreach (var item in book.Profiles)
            {
                if (item is null) { invalid++; continue; }
                Add(item.Name, item.Protocol, item.Address, item.Port?.ToString(CultureInfo.InvariantCulture),
                    user: item.User, folder: item.Folder, favorite: item.Favorite, guest: item.Guest, route: item.Route);
            }
        }

        public void Remmina(string text)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var active = false;
            foreach (var line in Lines(text))
            {
                if (line.StartsWith('[')) active = line.Equals("[remmina]", StringComparison.OrdinalIgnoreCase);
                if (!active) continue;
                var pair = line.Split('=', 2);
                if (pair.Length != 2) continue;
                var key = pair[0].Trim().ToLowerInvariant();
                if (key is "name" or "server" or "protocol" or "username" or "domain" or "group")
                    fields[key] = pair[1];
                if (key == "ssh_tunnel_enabled" && Flag(pair[1]))
                    alternativeSettings = true;
            }
            var type = fields.GetValueOrDefault("protocol");
            Add(fields.GetValueOrDefault("name"), type, fields.GetValueOrDefault("server"),
                user: WithDomain(type, fields.GetValueOrDefault("domain"), fields.GetValueOrDefault("username")),
                folder: fields.GetValueOrDefault("group"));
        }
    }
}
