namespace LogiSwitch.Cli.Commands;

/// <summary>A command line verb, such as <c>list</c> or <c>follow</c>.</summary>
public interface ICommand
{
    string Name { get; }

    /// <summary>Arguments shown in the help text, e.g. "&lt;mouse|keyboard&gt; &lt;1-3&gt;".</summary>
    string Arguments { get; }

    string Description { get; }

    Task<int> RunAsync(string[] args);
}
