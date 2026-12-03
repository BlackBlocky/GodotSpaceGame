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



    public void UpdateRelativePosition(Vector3d origin) {
        Vector3d relative = Position - origin;
        RelativePosition = new Vector3df((float)relative.x, (float)relative.y, (float)relative.z);
    }



    // TODO: Swtich functions between Dynamic and Keplerian


    // Calclates total velocity depending on the position parameter
    readonly Vector3d CalculateTotalAcceleration(Vector3d position, double t)
    {
        // Using planet positions in Keplerian Mode (They are always in Keplerian Mode)
        Vector3d gravityVector = Vector3d.Zero;

        Vector3d result = Acceleration + gravityVector;

        return result;
    }


    private Orbitum.Vector3d NextPosition;
    private Orbitum.Vector3d NextVelocity;

    // Using Velocity Verlet for Dynamic Step. t must be the time BEFORE the tick.
    public void DynamicPhysicsStep_CalcNext(double dt, double t)
    {
        Vector3d currentAcc = CalculateTotalAcceleration(Position, t);

        // Postion
        NextPosition = Position + (Velocity * dt) + (currentAcc * (0.5 * dt * dt));

        Vector3d newAcc = CalculateTotalAcceleration(NextPosition, t + dt);

        // Calc new velocity
        NextVelocity = Velocity + (currentAcc + newAcc) * (0.5 * dt);

        Acceleration = Vector3d.Zero; // Keep acceleration reset promise
    }

    public void DynamicPhysicsStep_Apply()
    {
        Position = NextPosition;
        Velocity = NextVelocity;
    }

    // TODO: Keplerian Mode step
}
