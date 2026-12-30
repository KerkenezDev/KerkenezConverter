namespace Kerkenez.Converter.Core.Abstractions;

public interface IToolRegistry
{
    IReadOnlyList<IConversionTool> All { get; }
    IConversionTool? GetById(string id);
    IConversionTool? FindByCommandOrAlias(string token);
    IReadOnlyList<IConversionTool> GetByCategory(ToolCategory category);
}

public sealed class ToolRegistry : IToolRegistry
{
    private readonly List<IConversionTool> _tools = [];
    private readonly Dictionary<string, IConversionTool> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IConversionTool> _byCommand = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IConversionTool> All => _tools;

    public ToolRegistry Register(IConversionTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var meta = tool.Metadata;

        if (string.IsNullOrWhiteSpace(meta.Id))
        {
            throw new ArgumentException("Tool ID cannot be empty.", nameof(tool));
        }

        if (_byId.ContainsKey(meta.Id))
        {
            throw new ArgumentException($"A tool with ID '{meta.Id}' is already registered.", nameof(tool));
        }

        if (string.IsNullOrWhiteSpace(meta.CliCommand))
        {
            throw new ArgumentException($"Tool '{meta.Id}' must define a CLI command.", nameof(tool));
        }

        if (_byCommand.ContainsKey(meta.CliCommand))
        {
            throw new ArgumentException(
                $"CLI command '{meta.CliCommand}' for tool '{meta.Id}' conflicts with an existing registration.",
                nameof(tool));
        }

        foreach (var alias in meta.CliAliases)
        {
            if (string.IsNullOrWhiteSpace(alias))
            {
                throw new ArgumentException($"Tool '{meta.Id}' contains an empty CLI alias.", nameof(tool));
            }

            if (_byCommand.ContainsKey(alias))
            {
                throw new ArgumentException(
                    $"CLI alias '{alias}' for tool '{meta.Id}' conflicts with an existing registration.",
                    nameof(tool));
            }
        }

        _tools.Add(tool);
        _byId[meta.Id] = tool;
        _byCommand[meta.CliCommand] = tool;
        foreach (var alias in meta.CliAliases)
        {
            _byCommand[alias] = tool;
        }

        return this;
    }

    public IConversionTool? GetById(string id) =>
        !string.IsNullOrWhiteSpace(id) && _byId.TryGetValue(id, out var tool) ? tool : null;

    public IConversionTool? FindByCommandOrAlias(string token) =>
        !string.IsNullOrWhiteSpace(token) && _byCommand.TryGetValue(token.Trim(), out var tool) ? tool : null;

    public IReadOnlyList<IConversionTool> GetByCategory(ToolCategory category) =>
        _tools.Where(t => t.Metadata.Category == category).ToArray();
}
