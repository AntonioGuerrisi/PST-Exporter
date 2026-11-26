using System.Text.RegularExpressions;
using Aspose.Email;
using Aspose.Email.Mapi;
using Aspose.Email.Storage.Pst;

namespace PstExporter;

internal sealed record Copy(StoredItem Item, string[] Folder);

internal sealed class PstWriter(Options options, Workspace workspace, Progress progress)
{
    private readonly List<string> parts = [];
    private readonly List<long> partCopies = [];
    private readonly List<Copy> current = [];
    private long copies;
    internal int Rebuilds { get; private set; }

    public void CheckOutputs()
    {
        var parent = Path.GetDirectoryName(options.Output)!;
        var expression = new Regex("^" + Regex.Escape(Path.GetFileNameWithoutExtension(options.Output)) +
            @"\.part[0-9]{3,}\.pst$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (Path.Exists(options.Output) || Directory.EnumerateFileSystemEntries(parent)
            .Any(path => expression.IsMatch(Path.GetFileName(path))))
            throw new ExportException("Esistono già PST per questa destinazione; non verranno sovrascritti.");
    }

    private void Create(string path)
    {
        using (var pst = PersonalStorage.Create(path, FileFormatVersion.Unicode))
            foreach (var folder in workspace.GetFolders())
                Folder(pst.RootFolder, folder);
        PrivateFiles.Restrict(path);
        if (options.MaxSize is { } limit && new FileInfo(path).Length > limit)
            throw new ExportException("Il limite PST è inferiore alla dimensione delle cartelle vuote.");
    }

    private void NewPart()
    {
        var path = Path.Combine(workspace.PstDirectory, $"part{parts.Count + 1:000}.pst");
        Create(path);
        parts.Add(path);
        partCopies.Add(0);
        current.Clear();
    }

    private static FolderInfo Folder(FolderInfo root, string[] path)
    {
        foreach (var name in path)
        {
            if (string.IsNullOrEmpty(name))
                throw new ExportException("Nome di cartella vuoto nei metadati.");
            root = root.GetSubFolder(name, false, false) ?? root.AddSubFolder(name, "IPF.Note");
        }
        return root;
    }

    private void Append(string path, Copy copy)
    {
        using var mail = MailMessage.Load(workspace.PathFor(copy.Item));
        using var message = MapiMessage.FromMailMessage(mail);
        foreach (var category in copy.Item.Message.Categories)
            FollowUpManager.AddCategory(message, category);
        var flags = copy.Item.Message.IsRead ? message.Flags | MapiMessageFlags.MSGFLAG_READ :
            message.Flags & ~MapiMessageFlags.MSGFLAG_READ;
        flags = copy.Item.Message.IsDraft ? flags | MapiMessageFlags.MSGFLAG_UNSENT :
            flags & ~MapiMessageFlags.MSGFLAG_UNSENT;
        message.SetMessageFlags(flags);
        if (copy.Item.Message.Received is { } received)
            message.DeliveryTime = received.UtcDateTime;
        using var pst = PersonalStorage.FromFile(path, true);
        Folder(pst.RootFolder, copy.Folder).AddMessage(message);
    }

    public void Build(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        CheckOutputs();
        if (new DirectoryInfo(workspace.PstDirectory).LinkTarget != null)
            throw new ExportException("La directory PST di lavoro non può essere un collegamento simbolico.");
        if (Directory.Exists(workspace.PstDirectory))
            Directory.Delete(workspace.PstDirectory, true);
        PrivateFiles.Directory(workspace.PstDirectory);
        progress.Phase("scrittura PST");
        NewPart();
        foreach (var item in workspace.Items())
        {
            workspace.ValidateItem(item);
            foreach (var folder in item.Message.Folders)
            {
                cancellation.ThrowIfCancellationRequested();
                var copy = new Copy(item, folder);
                Append(parts[^1], copy);
                if (options.MaxSize is { } limit && new FileInfo(parts[^1]).Length > limit)
                {
                    if (current.Count == 0)
                        throw new ExportException("Un singolo messaggio supera il limite PST: aumentare --max-size e riprendere.");
                    progress.Phase("ricostruzione della sola parte PST al limite");
                    var rebuilt = Path.Combine(workspace.PstDirectory, "rebuild.pst");
                    Create(rebuilt);
                    foreach (var previous in current)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        Append(rebuilt, previous);
                    }
                    if (new FileInfo(rebuilt).Length > limit)
                        throw new ExportException("La parte ricostruita supera il limite PST; checkpoint conservato.");
                    File.Move(rebuilt, parts[^1], true);
                    Rebuilds++;
                    NewPart();
                    Append(parts[^1], copy);
                    if (new FileInfo(parts[^1]).Length > limit)
                        throw new ExportException("Un singolo messaggio supera il limite PST: aumentare --max-size e riprendere.");
                    progress.Phase("scrittura PST");
                }
                if (options.MaxSize != null)
                    current.Add(copy);
                partCopies[^1]++;
                progress.Written(++copies, parts.Count);
            }
        }
        cancellation.ThrowIfCancellationRequested();
        progress.Phase("verifica struttura e dimensioni PST");
        for (var index = 0; index < parts.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = parts[index];
            using (var pst = PersonalStorage.FromFile(path, false))
            {
                var folders = new Stack<FolderInfo>();
                folders.Push(pst.RootFolder);
                long total = 0;
                while (folders.TryPop(out var folder))
                {
                    cancellation.ThrowIfCancellationRequested();
                    total += folder.ContentCount;
                    foreach (var child in folder.GetSubFolders()) folders.Push(child);
                }
                if (total != partCopies[index])
                    throw new ExportException("Il conteggio delle copie nel PST non corrisponde agli originali.");
            }
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            file.Flush(true);
        }
        var publication = parts.Select((path, index) => new PublicationPart(
            path, options.MaxSize == null ? options.Output :
                Path.Combine(Path.GetDirectoryName(options.Output)!, $"{Path.GetFileNameWithoutExtension(options.Output)}.part{index + 1:000}.pst"),
            PrivateFiles.Hash(path), new FileInfo(path).Length)).ToArray();
        workspace.SetPublication(new Publication(options.MaxSize, publication));
    }

    public string[] Publish(CancellationToken cancellation)
    {
        progress.Phase("verifica e pubblicazione PST");
        var publication = workspace.GetPublication();
        if (publication.Parts is null || publication.MaxSize != options.MaxSize || publication.Parts.Length == 0 ||
            options.MaxSize == null && publication.Parts.Length != 1)
            throw new ExportException("La pubblicazione salvata non corrisponde al limite richiesto.");
        for (var i = 0; i < publication.Parts.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var part = publication.Parts[i];
            var expectedSource = Path.Combine(workspace.PstDirectory, $"part{i + 1:000}.pst");
            var expectedDestination = options.MaxSize == null ? options.Output :
                Path.Combine(Path.GetDirectoryName(options.Output)!, $"{Path.GetFileNameWithoutExtension(options.Output)}.part{i + 1:000}.pst");
            if (part is null || part.Length <= 0 || part.Source != expectedSource || part.Destination != expectedDestination ||
                options.MaxSize is { } limit && part.Length > limit)
                throw new ExportException("Percorso o dimensione non validi nel checkpoint di pubblicazione.");
            if (Path.Exists(part.Destination))
            {
                if (new FileInfo(part.Destination).LinkTarget != null || !Matches(part.Destination, part))
                    throw new ExportException("Una destinazione esistente non corrisponde al PST del checkpoint.");
                continue;
            }
            if (!Matches(part.Source, part))
                throw new ExportException("Il PST preparato è mancante o alterato.");
            File.Move(part.Source, part.Destination, false);
        }
        return publication.Parts.Select(part => part.Destination).ToArray();
    }

    private static bool Matches(string path, PublicationPart part) =>
        File.Exists(path) && new FileInfo(path).LinkTarget == null &&
        new FileInfo(path).Length == part.Length && PrivateFiles.Hash(path) == part.Sha256;
}
