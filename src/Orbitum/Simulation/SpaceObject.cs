namespace Orbitum.Simulation;

using Orbitum;
using System.Numerics;

public struct SpaceObject(ulong id, Orbitum.Vector3d pos, Orbitum.Vector3d vel, Quaternion rot, double mass)
{
    public readonly ulong Id = id;
    public bool isValid = false;

    public Orbitum.Vector3d Position = pos;
    public Orbitum.Vector3d Velocity = vel;
    public Orbitum.Vector3d Acceleration = Orbitum.Vector3d.Zero; // Resets after every iteraion to zero
    public Quaternion Rotation = rot;

    public double Mass = mass;

    public Orbitum.Vector3df RelativePosition; // Used for godot

}
