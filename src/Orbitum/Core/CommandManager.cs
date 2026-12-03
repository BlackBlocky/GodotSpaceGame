using System.Numerics;
using System.Collections.Generic;
using Orbitum.Simulation;
using System.Collections.Concurrent;

namespace Orbitum.Core;

public class CommandManager(ILogger logger)
{
    private readonly ILogger logger = logger;

    public enum CommandType : byte
    {
        Invalid = 0,

        // Movement/Position
        AccelerateGlobal,
        AccelerateRelative,
        Teleport,
        SetVelocity,

        // Management
        SpawnObject,
        RemoveObject,
        SetOrbit, // Not implemented yet
    }

    private readonly struct SimulationCommand(
        CommandType type,
        ulong objectId = 0,
        Vector3d vector = default,
        int payloadIndex = -1)
    {
        public readonly CommandType Type = type;
        public readonly ulong ObjectId = objectId;
        public readonly Vector3d Vector = vector;
        public readonly int PayloadIndex = payloadIndex;
    }

    // Payloads
    private readonly struct SpawnObjectPayloadStruct(
        ulong jobId,
        Vector3d pos,
        Vector3d vel,
        Quaternion rot,
        double mass)
    {
        public readonly ulong jobId = jobId;
        public readonly Vector3d pos = pos;
        public readonly Vector3d vel = vel;
        public readonly Quaternion rot = rot;
        public readonly double mass = mass;
    }

    // ======== Logic =========

    public ConcurrentBag<(ulong, ulong)> jobIdToObjectIdBucked = []; // jobId, objectId

    private readonly object commandLock = new();
    private readonly object processLock = new();

    private List<SimulationCommand> pendingCommands = new(64);
    private List<SpawnObjectPayloadStruct> pendingSpawnPayloads = new(64); // contains spawn data

    private List<SimulationCommand> processingCommands = new(64);
    private List<SpawnObjectPayloadStruct> processingSpawnPayloads = new(64);

    // Not-thread safe!! Should only be called by the engine!
    internal void ProcessCommands(Simulation.Simulation simulation)
    {
        lock(processLock)
        {
            lock (commandLock) {
                if (pendingCommands.Count == 0)
                        return; // Skip this whole function if there is nothing to do (very likely)

                // Swap lists
                (pendingCommands, processingCommands) = (processingCommands, pendingCommands);
                (pendingSpawnPayloads, processingSpawnPayloads) = (processingSpawnPayloads, pendingSpawnPayloads);

                ClearPendingBuffers();
            }

            foreach (SimulationCommand cmd in processingCommands)
            {
                switch (cmd.Type)
                {
                    case CommandType.AccelerateGlobal:
                        CommandAccelerateGlobal(cmd, simulation);
                        break;

                    case CommandType.AccelerateRelative:
                        CommandAccelerateRelative(cmd, simulation);
                        break;

                    case CommandType.Teleport:
                        CommandTeleport(cmd, simulation);
                        break;

                    case CommandType.SetVelocity:
                        CommandSetVelocity(cmd, simulation);
                        break;

                    case CommandType.SpawnObject:
                        CommandSpawnObject(cmd, simulation);
                        break;

                    case CommandType.RemoveObject:
                        CommandRemoveObject(cmd, simulation);
                        break;

                    case CommandType.SetOrbit:
                        CommandSetOrbit(cmd, simulation);
                        break;

                    default:
                        logger.Error($"Command {cmd.Type.ToString()} not implemented yet!");
                        break;
                }
            }
        }
    }

    private void ClearPendingBuffers()
    {
        pendingCommands.Clear();

        pendingSpawnPayloads.Clear();
    }

    // ========= Command Processing ==========

    // returns -1 if object is invalid
    private int GetIndexAndValidate(ulong id, Simulation.Simulation simulation, CommandType commandType) {
        int index = simulation.GetSpaceObjectIndexById(id);
        if (index == -1 || !simulation.GetSpaceObjectByIndex(index).isValid) {
            logger.Error($"Tried to applay command {commandType.ToString()}, but a object with id {id} doesnt exist!");
            return -1;
        }

        return index;
    }

    private void CommandAccelerateGlobal(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        int index = GetIndexAndValidate(cmd.ObjectId, simulation, cmd.Type);
        if (index != -1) simulation.GetSpaceObjectByIndex(index).Acceleration += cmd.Vector;
    }

    private void CommandAccelerateRelative(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        logger.Warning("CommandAccelerateRelative not implemented yet!");
    }

    private void CommandTeleport(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        int index = GetIndexAndValidate(cmd.ObjectId, simulation, cmd.Type);
        if (index != -1) simulation.GetSpaceObjectByIndex(index).Position = cmd.Vector;
    }

    private void CommandSetVelocity(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        int index = GetIndexAndValidate(cmd.ObjectId, simulation, cmd.Type);
        if (index != -1) simulation.GetSpaceObjectByIndex(index).Velocity = cmd.Vector;
    }

    private void CommandSpawnObject(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        // TODO: Interface that returns create job to a form of (jobID -> spaceObjectId)
        SpawnObjectPayloadStruct spawnObjectPayloadStruct = processingSpawnPayloads[cmd.PayloadIndex];
        ref SpaceObject genObject = ref simulation.AddSpaceObjet(
            spawnObjectPayloadStruct.pos,
            spawnObjectPayloadStruct.vel,
            spawnObjectPayloadStruct.rot,
            spawnObjectPayloadStruct.mass
        );

        jobIdToObjectIdBucked.Add((spawnObjectPayloadStruct.jobId, genObject.Id));
    }

#pragma warning disable CA1822 // Disable warining that this method is not static
    private void CommandRemoveObject(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        // Remove method does error-handling
        simulation.RemoveSpaceObjectById(cmd.ObjectId);
    }
#pragma warning restore CA1822

    private void CommandSetOrbit(SimulationCommand cmd, Simulation.Simulation simulation)
    {
        logger.Warning("CommandSetOrbit not implemented yet!");
    }



    // ========= Commands =========

    public void AccelerateGlobal(ulong objectId, Orbitum.Vector3d amount)
    {
        lock (commandLock)
        {
            pendingCommands.Add(new SimulationCommand(CommandType.AccelerateGlobal, objectId, amount));
        }
    }

    public void Teleport(ulong objectId, Orbitum.Vector3d position)
    {
        lock (commandLock)
        {
            pendingCommands.Add(new SimulationCommand(CommandType.Teleport, objectId, position));
        }
    }

    public void SetVelocity(ulong objectId, Orbitum.Vector3d velocity)
    {
        lock (commandLock)
        {
            pendingCommands.Add(new SimulationCommand(CommandType.SetVelocity, objectId, velocity));
        }
    }

    public void SpawnObject(ulong jobId, Vector3d pos, Vector3d vel, Quaternion rot, double mass)
    {
        lock (commandLock)
        {
            pendingSpawnPayloads.Add(new SpawnObjectPayloadStruct(jobId, pos, vel, rot, mass));
            pendingCommands.Add(new SimulationCommand(CommandType.SpawnObject, 0, Vector3d.Zero, pendingSpawnPayloads.Count - 1));
        }
    }

    public void RemoveObject(ulong objectId)
    {
        lock (commandLock)
        {
            pendingCommands.Add(new SimulationCommand(CommandType.RemoveObject, objectId));
        }
    }

}
