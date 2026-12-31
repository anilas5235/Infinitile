using System.Runtime.CompilerServices;

// The tests reach what the game keeps to itself; the engine never knows the game.
[assembly: InternalsVisibleTo("Engine.Tests.EditMode")]
[assembly: InternalsVisibleTo("Engine.Tests.PlayMode")]
