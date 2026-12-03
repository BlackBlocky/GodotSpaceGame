namespace Orbitum.Simulation;

using System.Numerics;
using Orbitum;

public struct SpaceObjectOutput(ulong id, Vector3df relPos, Quaternion rot) {
    public ulong Id = id;
    public Vector3df RelativePosition = relPos;
    public Quaternion Rotation = rot;

    public readonly override string ToString() {
        return $"{{id:{Id}, relPos:{RelativePosition}, rot:{Rotation}}}";
    }
}
