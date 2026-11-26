using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PstExporter;

internal sealed record Item(string Id, string[][] Folders, string[] Categories, bool IsRead,
    bool IsDraft, DateTimeOffset? Received);
internal sealed record StoredItem(Item Message, string File, string Sha256, long Length);
internal sealed record PublicationPart(string Source, string Destination, string Sha256, long Length);
internal sealed record Publication(long? MaxSize, PublicationPart[] Parts);

internal static class PrivateFiles
{
    public static void Directory(string path)
    {
        if (new DirectoryInfo(path).LinkTarget != null)
            throw new ExportException("Una directory di lavoro non può essere un collegamento simbolico.");
        if (OperatingSystem.IsWindows())
            WindowsDirectory(path);
        else
        {
            System.IO.Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if ((File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                throw new ExportException("La directory di lavoro deve essere accessibile soltanto al proprietario (chmod 700).");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WindowsDirectory(string path)
    {
        var user = WindowsIdentity.GetCurrent().User ??
            throw new ExportException("Impossibile determinare l'utente Windows per proteggere il lavoro.");
        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var directory = new DirectoryInfo(path);
        if (directory.Exists)
            directory.SetAccessControl(security);
        else
            directory.Create(security);
    }

    public static FileStream Create(string path, FileMode mode = FileMode.Create, FileShare share = FileShare.None)
    {
        if (new FileInfo(path).LinkTarget != null)
            throw new ExportException("Un file di lavoro non può essere un collegamento simbolico.");
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = share };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    public static void Write(string path, byte[] content)
    {
        using (var stream = Create(path + ".tmp"))
        {
            stream.Write(content);
            stream.Flush(true);
        }
        File.Move(path + ".tmp", path, true);
    }

    public static void Json<T>(string path, T value) => Write(path, JsonSerializer.SerializeToUtf8Bytes(value));
    public static T Read<T>(string path) where T : class
    {
        if (new FileInfo(path).LinkTarget != null)
            throw new ExportException("Un checkpoint non può essere un collegamento simbolico.");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ??
            throw new ExportException("Checkpoint JSON vuoto o non valido.");
    }
    public static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

internal sealed class Workspace : IDisposable
{
    private readonly FileStream jobLock;
    private readonly FileStream journal;
    private readonly HashSet<string> ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> generations;
    public string Root { get; }
    public string MessageDirectory => Path.Combine(Root, "messages");
    public string PstDirectory => Path.Combine(Root, "pst");
    public long Count { get; private set; }
    public long Bytes { get; private set; }
    public bool SourceComplete => File.Exists(Path.Combine(Root, "source.complete"));
    public bool HasPublication => File.Exists(Path.Combine(Root, "publication.json"));

    public Workspace(Options options)
    {
        Root = options.WorkDirectory;
        var existed = Directory.Exists(Root);
        PrivateFiles.Directory(Root);
        jobLock = PrivateFiles.Create(Path.Combine(Root, "job.lock"), FileMode.OpenOrCreate);
        try
        {
            var identity = Path.Combine(Root, "identity.json");
            if (existed)
            {
                if (!options.Resume)
                    throw new ExportException("Esiste un lavoro precedente: usare --resume oppure un output diverso.");
                if (!File.Exists(identity) || PrivateFiles.Read<string>(identity) != options.Fingerprint())
                    throw new ExportException("Il checkpoint non corrisponde a casella, sorgente o parametri.");
            }
            else
                PrivateFiles.Json(identity, options.Fingerprint());
            PrivateFiles.Directory(MessageDirectory);
            foreach (var item in ReadJournal(repairTail: true))
            {
                ValidateItem(item);
                if (!ids.Add(item.Message.Id))
                    throw new ExportException("Il checkpoint contiene identificatori duplicati.");
                Count++;
                Bytes += item.Length;
            }
            var generationFile = Path.Combine(Root, "generations.json");
            generations = File.Exists(generationFile) ?
                PrivateFiles.Read<Dictionary<string, string>>(generationFile) : [];
            journal = PrivateFiles.Create(Path.Combine(Root, "index.jsonl"), FileMode.Append, FileShare.Read);
        }
        catch { jobLock.Dispose(); throw; }
    }

    public bool Contains(string id) => ids.Contains(id);
    public void Generation(string key, string value)
    {
        if (generations.TryGetValue(key, out var previous) && previous != value)
            throw new ExportException("UIDVALIDITY cambiato: la casella IMAP richiede un nuovo lavoro.");
        if (!generations.ContainsKey(key))
        {
            generations.Add(key, value);
            PrivateFiles.Json(Path.Combine(Root, "generations.json"), generations);
        }
    }

    public async Task Store(Item item, Stream content, CancellationToken cancellation)
    {
        ValidateMetadata(item);
        if (Contains(item.Id))
            return;
        try { await StoreNew(item, content, cancellation); }
        catch (IOException)
        {
            throw new ExportException("Scrittura del checkpoint non riuscita; verificare spazio e filesystem prima di riprendere.");
        }
    }

    private async Task StoreNew(Item item, Stream content, CancellationToken cancellation)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Id))) + ".eml";
        var path = Path.Combine(MessageDirectory, name);
        using (var file = PrivateFiles.Create(path + ".partial"))
        {
            await content.CopyToAsync(file, cancellation);
            file.Flush(true);
        }
        cancellation.ThrowIfCancellationRequested();
        File.Move(path + ".partial", path, true);
        var entry = new StoredItem(item, name, PrivateFiles.Hash(path), new FileInfo(path).Length);
        var record = JsonSerializer.SerializeToUtf8Bytes(entry);
        var start = journal.Position;
        try
        {
            journal.Write(record);
            journal.WriteByte((byte)'\n');
            journal.Flush(true);
        }
        catch
        {
            try { journal.SetLength(start); journal.Flush(true); }
            catch (IOException) { }
            throw;
        }
        ids.Add(item.Id);
        Count++;
        Bytes += entry.Length;
    }

    public void SetFolders(string[][] folders) => PrivateFiles.Json(Path.Combine(Root, "folders.json"), folders);
    public string[][] GetFolders()
    {
        var folders = PrivateFiles.Read<string[][]>(Path.Combine(Root, "folders.json"));
        if (folders.Any(folder => folder is null || folder.Length == 0 || folder.Any(string.IsNullOrEmpty)))
            throw new ExportException("Cartelle del checkpoint non valide.");
        return folders;
    }
    public void CompleteSource() => PrivateFiles.Write(Path.Combine(Root, "source.complete"), []);
    public IEnumerable<StoredItem> Items() => ReadJournal(repairTail: false);
    public string PathFor(StoredItem item) => Path.Combine(MessageDirectory, item.File);
    public Publication GetPublication() => PrivateFiles.Read<Publication>(Path.Combine(Root, "publication.json"));
    public void SetPublication(Publication value) => PrivateFiles.Json(Path.Combine(Root, "publication.json"), value);

    public void ValidateItem(StoredItem item)
    {
        ValidateMetadata(item.Message);
        if (item.Length < 0)
            throw new ExportException("Metadati del checkpoint non validi.");
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Message.Id))) + ".eml";
        if (item.File != expected)
            throw new ExportException("Percorso non valido nel checkpoint.");
        var path = PathFor(item);
        if (!File.Exists(path) || new FileInfo(path).LinkTarget != null ||
            new FileInfo(path).Length != item.Length || PrivateFiles.Hash(path) != item.Sha256)
            throw new ExportException("Un messaggio del checkpoint è mancante o alterato.");
    }

    private static void ValidateMetadata(Item item)
    {
        if (item is null || string.IsNullOrEmpty(item.Id) || item.Folders is null ||
            item.Folders.Length == 0 || item.Folders.Any(folder => folder is null ||
                folder.Length == 0 || folder.Any(string.IsNullOrEmpty)) || item.Categories is null ||
            item.Categories.Any(string.IsNullOrEmpty))
            throw new ExportException("Metadati del messaggio non validi.");
    }

    private IEnumerable<StoredItem> ReadJournal(bool repairTail)
    {
        var path = Path.Combine(Root, "index.jsonl");
        if (!File.Exists(path))
            yield break;
        if (new FileInfo(path).LinkTarget != null)
            throw new ExportException("Il journal non può essere un collegamento simbolico.");
        if (repairTail)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (file.Length > 0)
            {
                file.Position = file.Length - 1;
                if (file.ReadByte() != '\n')
                {
                    var position = file.Length - 1;
                    while (position >= 0)
                    {
                        file.Position = position;
                        if (file.ReadByte() == '\n')
                            break;
                        position--;
                    }
                    file.SetLength(position + 1);
                    file.Flush(true);
                }
            }
        }
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        while (reader.ReadLine() is { } line)
            yield return JsonSerializer.Deserialize<StoredItem>(line) ??
                throw new ExportException("Checkpoint non valido.");
    }

    public void Dispose()
    {
        try { journal.Dispose(); }
        finally { jobLock.Dispose(); }
    }
}
