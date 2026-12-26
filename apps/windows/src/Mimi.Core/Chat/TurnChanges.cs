namespace Mimi.Core.Chat;

/// <summary>A file the latest turn wrote: how many lines went in and out, and the change itself as text.</summary>
public sealed record TurnChange(string Path, int Added, int Removed, string Text);

/// <summary>The files the agent changed since the person last said something, read from the changes drawn in the conversation.</summary>
public static class TurnChanges
{
    public static IReadOnlyList<TurnChange> Of(IReadOnlyList<CodeLine> lines)
    {
        var start = 0;
        for (var i = 0; i < lines.Count; i++) if (lines[i] is CodeLine.User) start = i + 1;
        var files = new List<(string Path, List<DiffLine> Lines)>();
        foreach (var command in lines.Skip(start).OfType<CodeLine.Command>())
        {
            // A change that failed (or is still waiting) did not happen.
            if (command.Ok != true || command.Diff is null) continue;
            List<DiffLine>? open = null;
            foreach (var line in command.Diff)
            {
                if (line.Kind != DiffKind.File)
                {
                    open?.Add(line);
                    continue;
                }
                var known = files.FindIndex(file => file.Path == line.Text);
                if (known < 0)
                {
                    files.Add((line.Text, []));
                    known = files.Count - 1;
                }
                open = files[known].Lines;
            }
        }
        return files.Select(file => new TurnChange(
            file.Path,
            file.Lines.Count(line => line.Kind == DiffKind.Added),
            file.Lines.Count(line => line.Kind == DiffKind.Removed),
            string.Join("\n", file.Lines.Select(line => line.Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "- ", _ => "  " } + line.Text)))).ToList();
    }
}
