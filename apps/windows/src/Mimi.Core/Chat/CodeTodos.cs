using System.Text.Json;

namespace Mimi.Core.Chat;

public enum TodoState { Pending, Running, Done, Skipped }

public sealed record TodoItem(string Text, TodoState State);

/// <summary>The task list an agent keeps with <c>todo_write</c> (core: chat/plan-tools.ts), as it stands now.</summary>
public static class CodeTodos
{
    /// <summary>The list in a <c>todo_write</c> call's input; null when the input is not one.</summary>
    public static IReadOnlyList<TodoItem>? Read(string tool, JsonElement input)
    {
        if (tool != "todo_write" || input.ValueKind != JsonValueKind.Object) return null;
        if (!input.TryGetProperty("todos", out var todos) || todos.ValueKind != JsonValueKind.Array) return null;
        var items = new List<TodoItem>();
        foreach (var todo in todos.EnumerateArray())
        {
            if (todo.ValueKind != JsonValueKind.Object || !todo.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) continue;
            var status = todo.TryGetProperty("status", out var given) && given.ValueKind == JsonValueKind.String ? given.GetString() : null;
            items.Add(new TodoItem(text.GetString() ?? "", status switch
            {
                "in_progress" => TodoState.Running,
                "done" => TodoState.Done,
                "skipped" => TodoState.Skipped,
                _ => TodoState.Pending,
            }));
        }
        return items;
    }

    /// <summary>
    /// The newest list of the conversation. A finished one goes away once the person asks for something else;
    /// one with steps left stays, so what was not done is not forgotten.
    /// </summary>
    public static IReadOnlyList<TodoItem> Of(IReadOnlyList<CodeLine> lines)
    {
        for (var at = lines.Count - 1; at >= 0; at--)
        {
            if (lines[at] is not CodeLine.Command { Todos: { } todos, Ok: not false }) continue;
            var finished = todos.All(todo => todo.State is TodoState.Done or TodoState.Skipped);
            return finished && lines.Skip(at + 1).Any(line => line is CodeLine.User) ? [] : todos;
        }
        return [];
    }

    /// <summary>The list's own calls are not drawn as commands: the box shows what they say. A failed one is.</summary>
    public static bool Hides(CodeLine line) =>
        line is CodeLine.Command { Ok: not false } command && (command.Todos is not null || command.Name == "todo_read");
}
