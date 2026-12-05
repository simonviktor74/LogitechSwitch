namespace LogiSwitch.Core.Switching;

/// <summary>What <see cref="FollowSupervisor"/> is doing right now.</summary>
/// <param name="Running">Started and not paused.</param>
/// <param name="Active">The keyboard is on this computer and its Easy-Switch keys are diverted.</param>
/// <param name="Channel">This computer's channel (1-3), when known.</param>
/// <param name="Keyboard">Keyboard name, when connected here.</param>
/// <param name="Mouse">Mouse name, when connected here.</param>
public sealed record FollowStatus(bool Running, bool Active, int? Channel, string? Keyboard, string? Mouse);
