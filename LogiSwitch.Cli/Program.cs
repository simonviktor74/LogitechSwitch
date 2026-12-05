using LogiSwitch.Cli.Commands;

ICommand[] commands =
[
    new ListCommand(),
    new SwitchCommand(),
    new WatchCommand(),
    new DivertTestCommand(),
    new FollowCommand(),
    new RestoreCommand(),
];

var command = args.Length > 0
    ? commands.FirstOrDefault(c => c.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase))
    : null;

if (command == null)
{
    Console.WriteLine("LogiSwitch - make the mouse follow the keyboard's Easy-Switch.\n");
    foreach (var c in commands)
        Console.WriteLine($"  {$"{c.Name} {c.Arguments}",-38} {c.Description}");
    return args.Length == 0 ? 0 : 2;
}

return await command.RunAsync(args[1..]);
