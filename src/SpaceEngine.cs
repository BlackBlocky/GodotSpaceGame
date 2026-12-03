using Godot;
using System;
using System.Threading;

using Orbitum.Core;
using Orbitum;
using Orbitum.Test;

public class SpaceEngineGodotLogger : ILogger {

    public void Info(string message) {
        message = message
            .Replace("\u001b[1;31m", "[color=red][b]")
            .Replace("\u001b[1;32m", "[color=green][b]")
            .Replace("\u001b[1m", "[b]")
            .Replace("\u001b[39m", "[/color]")
            .Replace("\u001b[22m", "[/b]")
            .Replace("\u001b[22;39m", "[/b][/color]");

        GD.PrintRich("Orbitum: " + message);
    }

    public void Warning(string message)
        => GD.PushWarning("Orbitum: " + message);

    public void Error(string message)
        => GD.PushError("Orbitum: " + message);
}

public partial class SpaceEngine : Node
{
    readonly Core core = new(new SpaceEngineGodotLogger());

    // Called when the node enters the scene tree for the first time.
    public override void _Ready()
    {
        Thread simulationThread = new(core.CoreSimulationLoop);
        simulationThread.Start();

        // Add test commands
        core.command.SpawnObject(0, new Orbitum.Vector3d(0, 0, 0), new Orbitum.Vector3d(1, 1, 0), System.Numerics.Quaternion.Identity, 100);
        core.command.SpawnObject(1, new Orbitum.Vector3d(10, 9, 8), new Orbitum.Vector3d(0, 0, 1), System.Numerics.Quaternion.Identity, 100);

        TestRunner.RunTests(new SpaceEngineGodotLogger());
    }

    // Called every frame. 'delta' is the elapsed time since the previous frame.
    public override void _Process(double delta)
    {

    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey key
            && key.Pressed
            && !key.Echo
            && key.Keycode == Key.Space)
        {
            core.RequestSimulationTick();

            var output = core.simulation.RequestSpaceObjectOutput();
            if (output != null) foreach (var item in output)
            {
                foreach(var item2 in item) {
                    GD.Print(item2.ToString());
                }
            }
            else GD.Print("Output is null");
        }
    }
}
