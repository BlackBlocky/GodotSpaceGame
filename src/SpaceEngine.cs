using Godot;
using System;
using System.Threading;
using System.Collections.Generic;

using Orbitum.Core;
using Orbitum;
using Orbitum.Test;
using Orbitum.Simulation;
using System.IO;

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
    public static SpaceEngine Instance { get; private set; } = null!;
    private Thread? simulationThread = null;

    public override void _EnterTree()
    {
        Instance = this;

#pragma warning disable CS0162
        if (false)
        { // Just an ez test toggle :P
            // Orbitum Config (Be ready immediatly) ============
            simulationThread = new(core.CoreSimulationLoop);
            simulationThread.Start();
        }
        else
        {
            // Running tests in another thread, to not be blocking.
            new Thread(() => TestRunner.RunTests(new SpaceEngineGodotLogger(), true, false)).Start();
        }
#pragma warning restore CS0162
    }

    readonly Core core = new(new SpaceEngineGodotLogger());

    public override void _Ready()
    {
        SetProcessInput(true);

        // Godot Connfig ============
        ProcessPhysicsPriority = -100;
    }

    /*
    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey key
            && key.Pressed
            && !key.Echo
            && key.Keycode == Key.Space)
        {
            core.RequestSimulationTick();
        }
    }
    */

    public override void _ExitTree()
    {
        core.Stop();
        simulationThread?.Join();

        Instance = null!;
    }


    // =========== HALF IMPLEMNTATION ==============

    public override void _Process(double delta)
    {
        TickScheduler(delta);
    }

    private double tickTimeCollector = 0.0;

    private void TickScheduler(double dt)
    {
        tickTimeCollector += dt;
        while (tickTimeCollector >= Core.DELTA_TIME)
        {
            tickTimeCollector -= Core.DELTA_TIME;

            CallGodotOrbitumUpdate(Core.DELTA_TIME); // Call this before in case of commands etc.
            core.RequestSimulationTick();
        }
    }

    private static readonly StringName OrbitumUpdateMethod =
        new("_orbitum_update");

    private void CallGodotOrbitumUpdate(double dt) {
        foreach (Node3D node in objectIdToNode3d.Values) {
            node.Call(OrbitumUpdateMethod, dt);
        }
    }

    // ===========  GODOT IMPLEMNTATION =============

    private readonly Dictionary<ulong, Node3D> jobIdToNodeReference = []; // jobId, obnodeReference
    private readonly Dictionary<ulong, Node3D> objectIdToNode3d = []; // objectId, nodeReference


    // Purpose: Sync Obritum State with godot, using objectIdToNode3d for maximum performance
    //          Also check for finished jobIds
    //          (ProcessPhysicsPriority = -100) set
    public override void _PhysicsProcess(double dt)
    {
        // Pull all jobIds and sync
        while (core.command.jobIdToObjectIdBucked.TryTake(out var value))
        {
            if (!jobIdToNodeReference.Remove(value.Item1, out var node))
                continue;

            if (!GodotObject.IsInstanceValid(node))
            {
                // TODO: Remove orphaned Orbitum object.
                continue;
            }

            objectIdToNode3d.Add(value.Item2, node);
            node.Set("orbitum_id", checked((long)value.Item2));
        }

        // Update all connected Objects (using single thread because scene-tree operations are not thread safe)
        List<List<SpaceObjectOutput>>? updatedObjectList = core.simulation.RequestSpaceObjectOutput();
        if (updatedObjectList == null) return;

        foreach (List<SpaceObjectOutput> subList in updatedObjectList) {
            foreach (SpaceObjectOutput current in subList) {

                if (!objectIdToNode3d.TryGetValue(current.Id, out var godotObject)) {
                    GD.PushError($"Orbitum Object with Id={current.Id} was updated, but there is no Godot Reference!");
                    continue;
                }

                Godot.Vector3 gPos = new(
                    current.RelativePosition.x,
                    current.RelativePosition.y,
                    current.RelativePosition.z
                );
                godotObject.Set("next_position", gPos);

                Godot.Quaternion gRot = new(
                    current.Rotation.X,
                    current.Rotation.Y,
                    current.Rotation.Z,
                    current.Rotation.W
                );
                godotObject.Set("next_rotation", gRot);

            }
        }
    }

    // Regsiter object in jobId, and queue creation command
    public void RegisterAndSpawnObject(long jobId, Node3D node,
        Godot.Vector3 pos, Godot.Vector3 vel, Godot.Quaternion rot, double mass)
    {
        jobIdToNodeReference.Add(checked((ulong)jobId), node);

        Orbitum.Vector3d cPos = new(pos.X, pos.Y, pos.Z);
        Orbitum.Vector3d cVel = new(vel.X, vel.Y, vel.Z);
        System.Numerics.Quaternion cRot = new(rot.X, rot.Y, rot.Z, rot.W);

        core.command.SpawnObject(checked((ulong)jobId), cPos, cVel, cRot, mass);
    }




    // =============== GODOT COMMAND IMPLEMENTATION ======================

    public void Command_AccelerateGlobal(long objectId, Godot.Vector3 amount)
    {
        if (objectId <= 0)
        {
            GD.PushWarning($"Invalid objectId: {objectId}");
            return;
        }

        ulong cObjectId = (ulong)objectId;

        if (!objectIdToNode3d.ContainsKey(cObjectId))
        {
            GD.PushWarning($"Object {cObjectId} is not registered.");
            return;
        }

        Orbitum.Vector3d cAmount = new(
            amount.X,
            amount.Y,
            amount.Z
        );

        core.command.AccelerateGlobal(cObjectId, cAmount);
    }

}
