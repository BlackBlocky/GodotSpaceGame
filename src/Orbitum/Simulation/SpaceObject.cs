namespace Orbitum.Simulation;

using Orbitum;
using Orbitum.Test;
using System.Collections.Generic;
using System.Numerics;

public struct SpaceObject(ulong id, Orbitum.Vector3d pos, Orbitum.Vector3d vel, Quaternion rot, double mass)
{
    public readonly ulong Id = id;
    public bool isValid = false;
    public bool isPlanet = false;

    public Orbitum.Vector3d Position = pos;
    public Orbitum.Vector3d Velocity = vel; // If non-planet parent, Velocity will be set to 0. (leaving set to parten NextVelocity)
    public Orbitum.Vector3d Acceleration = Orbitum.Vector3d.Zero; // Resets after every iteraion to zero
    public Quaternion Rotation = rot;

    // Delta values from after -> current after calling "DynamicPhysicsStep_CalcNext()"
    public Orbitum.Vector3d PositionDelta = Orbitum.Vector3d.Zero;
    public Quaternion RotationDelta = Quaternion.Identity;

    public double Mass = mass;

    // TODO: Handle parent destruction velcoity handling

    // Note: Id = 0 is unvalid (no parent). Only set with SetParent() (Expect Tick loop)
    // Note: Parents that are not a Planet basically ignore physics. (Used e.g. for a player in a ship)
    public ulong parentId = 0;
    public bool isParentPlanet = false;
    public bool parentIsInvalid = false; // Set if invalidtility was found.
    public bool parentTreeWasChanged = false;
    public Vector3d SafedParentVelocity = Orbitum.Vector3d.Zero;
    public Vector3d PreTickSafedParentVelocity = Orbitum.Vector3d.Zero; // Thread safety buffer
    // (parentIsInvalid is technially thread-unsafe, but in this case atomar (different threads will only write true))

    public Orbitum.Vector3df RelativePosition; // Used for godot. (How far is the object from e.g. the player)


    // WARNING: Circular parent relationships are not supported.
    // Creating a cycle in the parent hierarchy will cause an infinite
    // loop during parent traversal and may eventually exhaust memory.
    // The caller is responsible for ensuring an acyclic parent hierarchy.
    // TODO: Implement cycle prevention when assigning parents.

    // TODO:
    /*
    public enum ParentingMode : byte
    {
        KeepGlobalVelocity,
        MatchParentVelocity
    }
    */

    // Not thread and not inTick safe!
    public void SetParent(ulong newParentId, bool isNewParentPlanet, Vector3d parentVelocity)
    {
        parentId = newParentId;
        parentIsInvalid = false;
        isParentPlanet = isNewParentPlanet;

        // Only relative Velocity on non planets
        if (!isNewParentPlanet) Velocity = Vector3d.Zero; // Switching to realtive velocity
    }

    // Not thread safe is parent tranveringing is happend at the same time!
    public void RemoveParent(ref SpaceObject parentObj, ILogger logger)
    {
        if (parentObj.isValid && parentObj.Id != parentId)
        {
            logger.Error($"Tried to remove parent with id {parentObj.Id}, but the parent of the object {Id} is {parentId}");
            return;
        }

        parentId = 0;
        parentIsInvalid = false;

        // use SafedParentVelocity if there no higher parents
        // if there are, use higher parent velocity and reparent to it
        if (!parentObj.isValid || parentObj.parentId == 0)
        {
            Velocity += SafedParentVelocity; // Keep SpaceObject relative velocity
        }
        else
        {
            Vector3d safedVelocity = Velocity; // Keep own velocity

            if (!isParentPlanet) // if not planet, added parent Velocity
                safedVelocity += parentObj.Velocity;

            SetParent(
                parentObj.parentId,
                parentObj.isParentPlanet,
                parentObj.Velocity
            );

            Velocity = safedVelocity;
        }
    }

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


    public Orbitum.Vector3d NextPosition;
    public Orbitum.Vector3d NextVelocity;

    // Known limitation:
    // Consecutive parent deletions within adjacent simulation ticks
    // may cause incorrect inherited velocity due to stale cached data.
    public Orbitum.Vector3d NextVelcoityParentFix;

    public Orbitum.Vector3d PreTickVelocity { get; private set; } = new();

    // Using Velocity Verlet for Dynamic Step. t must be the time BEFORE the tick.
    public void DynamicPhysicsStep_CalcNext(double dt, double t)
    {
        Vector3d currentAcc = CalculateTotalAcceleration(Position, t);

        // Postion
        NextPosition = Position + (Velocity * dt) + (currentAcc * (0.5 * dt * dt));

        Vector3d newAcc = CalculateTotalAcceleration(NextPosition, t + dt);

        // Calc new velocity
        NextVelocity = Velocity + (currentAcc + newAcc) * (0.5 * dt);
        PreTickVelocity = Velocity;

        Acceleration = Vector3d.Zero; // Keep acceleration reset promise

        // Calculate deltas (for parenting)
        PositionDelta = NextPosition - Position;
        RotationDelta = Rotation - Rotation; // Rotation physics not implemented yet
    }

    public void DynamicPhysicsStep_Apply(List<(Vector3d positionDelta, Quaternion rotationDelta)> parentsDeltaDataList)
    {
        Position = NextPosition;
        Velocity = NextVelocity + NextVelcoityParentFix;
        NextVelcoityParentFix = Vector3d.Zero;

        // Add Parent Deltas, if there is a parent. (And its not a planet)
        foreach((Vector3d positionDelta, Quaternion rotationDelta) in parentsDeltaDataList) {
            Position += positionDelta;
            Rotation += rotationDelta;
        }
    }

    // TODO: Keplerian Mode step










    // ================= TESTS =================
    // Tests generated by ChatGPT (OpenAI).
    // Tests cover dynamic movement without gravitational sources.

    private const double TEST_TOLERANCE = 1e-9;

    private static SpaceObject CreateTestObject(
        Vector3d position,
        Vector3d velocity
    )
    {
        return new SpaceObject(
            1,
            position,
            velocity,
            Quaternion.Identity,
            100
        ) { isValid = true };
    }

    private static void PerformTestTick(
        ref SpaceObject obj, double dt, double t)
    {
        obj.DynamicPhysicsStep_CalcNext(dt, t);
        obj.DynamicPhysicsStep_Apply([]);
    }


    // ================= MOVEMENT =================

    [OrbitumTest("SpaceObject - Dynamic - Stationary")]
    static void TestStationary()
    {
        SpaceObject obj = CreateTestObject(
            new Vector3d(10, 20, 30),
            Vector3d.Zero
        );

        const double dt = 0.25;

        for (int i = 0; i < 100; i++)
            PerformTestTick(ref obj, dt, i * dt);

        Assert.ApproximatelyEqual(new Vector3d(10, 20, 30), obj.Position);
        Assert.ApproximatelyEqual(Vector3d.Zero, obj.Velocity);
    }


    [OrbitumTest("SpaceObject - Dynamic - ConstantVelocity")]
    static void TestConstantVelocity()
    {
        SpaceObject obj = CreateTestObject(
            new Vector3d(10, 20, 30),
            new Vector3d(2, -4, 8)
        );

        const double dt = 0.25;

        // Simulate 10 seconds
        for (int i = 0; i < 40; i++)
            PerformTestTick(ref obj, dt, i * dt);

        Assert.ApproximatelyEqual(new Vector3d(30, -20, 110), obj.Position);
        Assert.ApproximatelyEqual(new Vector3d(2, -4, 8), obj.Velocity);
    }


    [OrbitumTest("SpaceObject - Dynamic - ConstantAcceleration")]
    static void TestConstantAcceleration()
    {
        SpaceObject obj = CreateTestObject(
            Vector3d.Zero,
            Vector3d.Zero
        );

        const double dt = 0.25;

        // Simulate constant acceleration over 4 seconds.
        for (int i = 0; i < 16; i++)
        {
            obj.Acceleration += new Vector3d(2, 4, -6);

            PerformTestTick(ref obj, dt, i * dt);
        }

        Assert.ApproximatelyEqual(new Vector3d(16, 32, -48), obj.Position);
        Assert.ApproximatelyEqual(new Vector3d(8, 16, -24), obj.Velocity);
    }


    // ================= ACCELERATION =================

    [OrbitumTest("SpaceObject - Dynamic - AccelerationReset")]
    static void TestAccelerationReset()
    {
        SpaceObject obj = CreateTestObject(
            Vector3d.Zero,
            Vector3d.Zero
        );

        const double dt = 0.25;

        obj.Acceleration += new Vector3d(8, 0, 0);

        PerformTestTick(ref obj, dt, 0);

        Assert.ApproximatelyEqual(Vector3d.Zero, obj.Acceleration);
        Assert.ApproximatelyEqual(new Vector3d(2, 0, 0), obj.Velocity);
        Assert.ApproximatelyEqual(new Vector3d(0.25, 0, 0), obj.Position);

        // Second tick without external acceleration.
        PerformTestTick(ref obj, dt, dt);

        Assert.ApproximatelyEqual(new Vector3d(2, 0, 0), obj.Velocity);
        Assert.ApproximatelyEqual(new Vector3d(0.75, 0, 0), obj.Position);
    }


    [OrbitumTest("SpaceObject - Dynamic - MultipleAccelerations")]
    static void TestMultipleAccelerations()
    {
        SpaceObject obj = CreateTestObject(
            Vector3d.Zero,
            Vector3d.Zero
        );

        obj.Acceleration += new Vector3d(4, 8, 0);
        obj.Acceleration += new Vector3d(4, -4, 8);
        obj.Acceleration += new Vector3d(0, -4, -8);

        PerformTestTick(ref obj, 0.25, 0);

        Assert.ApproximatelyEqual(new Vector3d(2, 0, 0), obj.Velocity);
        Assert.ApproximatelyEqual(new Vector3d(0.25, 0, 0), obj.Position);
        Assert.ApproximatelyEqual(Vector3d.Zero, obj.Acceleration);
    }


    [OrbitumTest("SpaceObject - Dynamic - NegativeAcceleration")]
    static void TestNegativeAcceleration()
    {
        SpaceObject obj = CreateTestObject(
            Vector3d.Zero,
            new Vector3d(10, 0, 0)
        );

        const double dt = 0.25;

        // Decelerate for two seconds.
        for (int i = 0; i < 8; i++)
        {
            obj.Acceleration += new Vector3d(-5, 0, 0);

            PerformTestTick(ref obj, dt, i * dt);
        }

        Assert.ApproximatelyEqual(Vector3d.Zero, obj.Velocity);
        Assert.ApproximatelyEqual(new Vector3d(10, 0, 0), obj.Position);
    }


    // ================= TIMESTEP =================

    [OrbitumTest("SpaceObject - Dynamic - TickrateIndependence")]
    static void TestTickrateIndependence()
    {
        int[] tickrates = { 10, 20, 30, 60, 120 };

        foreach (int tps in tickrates)
        {
            SpaceObject obj = CreateTestObject(
                Vector3d.Zero,
                new Vector3d(5, 0, 0)
            );

            double dt = 1.0 / tps;

            // Simulate 10 seconds at different tickrates.
            for (int i = 0; i < tps * 10; i++)
            {
                obj.Acceleration += new Vector3d(2, 0, 0);

                PerformTestTick(ref obj, dt, i * dt);
            }

            Assert.ApproximatelyEqual(new Vector3d(150, 0, 0), obj.Position);
            Assert.ApproximatelyEqual(new Vector3d(25, 0, 0), obj.Velocity);
        }
    }


    // ================= STAGED UPDATE =================

    [OrbitumTest("SpaceObject - Dynamic - StagedUpdate")]
    static void TestStagedUpdate()
    {
        SpaceObject obj = CreateTestObject(
            Vector3d.Zero,
            new Vector3d(4, 0, 0)
        );

        obj.Acceleration += new Vector3d(8, 0, 0);

        obj.DynamicPhysicsStep_CalcNext(0.25, 0);

        // Position and velocity must not change before Apply.
        Assert.ApproximatelyEqual(Vector3d.Zero, obj.Position);
        Assert.ApproximatelyEqual(new Vector3d(4, 0, 0), obj.Velocity);

        obj.DynamicPhysicsStep_Apply([]);

        Assert.ApproximatelyEqual(new Vector3d(1.25, 0, 0), obj.Position);
        Assert.ApproximatelyEqual(new Vector3d(6, 0, 0), obj.Velocity);
    }


    // ================= COORDINATES =================

    [OrbitumTest("SpaceObject - RelativePosition - LargeCoordinates")]
    static void TestRelativePosition()
    {
        SpaceObject obj = CreateTestObject(
            new Vector3d(
                1_000_000_000_000.25,
                1_000_000_000_000.50,
                1_000_000_000_000.75
            ),
            Vector3d.Zero
        );

        Vector3d origin = new Vector3d(
            1_000_000_000_000,
            1_000_000_000_000,
            1_000_000_000_000
        );

        obj.UpdateRelativePosition(origin);

        Assert.ApproximatelyEqual(
            new Vector3d(0.25, 0.50, 0.75),
            new Vector3d(
                obj.RelativePosition.x,
                obj.RelativePosition.y,
                obj.RelativePosition.z
            )
        );
    }

}
