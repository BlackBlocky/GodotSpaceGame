using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using System.Numerics;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Concurrent;
using System;
using System.Diagnostics;
using Orbitum.Test;

namespace Orbitum.Simulation;

public class Simulation(ILogger logger)
{
    // General notes:
    // - refs to SpaceObjects should not be safed in any way beyond a tick
    // - negative indicies are undefined behavior
    // - when recieveing a SpaceObject, ALWAYS check the isValid flag

    private readonly ILogger logger = logger;

    private ulong idCounter = 1; // Note: Id = 0 is a unvalid ID!!!
    public const int CLEANUP_INTERVALL_SECONDS = 32;

    public const int PAGE_SIZE = 128;
    private readonly IndexQueue indexQueue = new();
    private readonly List<ArrayPage<SpaceObject>?> spaceObjects = new(1);
    private readonly Dictionary<ulong, int> objectIdToIndex = new(PAGE_SIZE);

    public ulong PassedTicks { get; private set; } = 0;

    private readonly Object spaceObjectOutputsLock = new();
    // Lock the bag with lock(SpaceObjectOutputsLock) before using it. (Thread safety)
    private List<List<SpaceObjectOutput>> spaceObjectOutputsBufferCurrent = [];
    private List<List<SpaceObjectOutput>> spaceObjectOutputsBufferNext = [];
    private List<List<SpaceObjectOutput>> spaceObjectOutputsBufferRequested = []; // Third buffer used for reading.
    private bool newOutputAvailable = false;

    // ================= Source =================

    private SpaceObject invalidObject = default; // Unsafe cause it could be changed (just dont mess with it lol)
    public ref SpaceObject GetSpaceObjectByIndex(int index)
    {
        int page = index / PAGE_SIZE;
        int pageIndex = index % PAGE_SIZE;

        if ((spaceObjects.Count <= page) || (spaceObjects[page] == null))
        {
            logger.Error($"Tried to acces SpaceObject at index {index}, but it is null");
            return ref invalidObject;
        }

        // Note: Returning invalid SpaceObjects is intended. Its inteded that they being checked on validtility
        return ref spaceObjects[page]!.Array[pageIndex];
    }

    // Non-Tread safe!
    public ref SpaceObject AddSpaceObjet(Orbitum.Vector3d pos, Orbitum.Vector3d vel, Quaternion rot, double mass)
        => ref AddSpaceObjet(idCounter++, pos, vel, rot, mass);

    private ref SpaceObject AddSpaceObjet(ulong id, Orbitum.Vector3d pos, Orbitum.Vector3d vel, Quaternion rot, double mass)
    {
        int targetIndex = indexQueue.GetIndex();

        int page = targetIndex / PAGE_SIZE;
        int pageIndex = targetIndex % PAGE_SIZE;

        // IndexQueue always returns the smallest available index.
        // Therefore, a new page can only be allocated directly after
        // the last existing page, even after cleanup has trimmed the list.
        if (page >= spaceObjects.Count) spaceObjects.Add(new ArrayPage<SpaceObject>(PAGE_SIZE));
        if (spaceObjects[page] == null) spaceObjects[page] = new ArrayPage<SpaceObject>(PAGE_SIZE);

        ArrayPage<SpaceObject> currentPage = spaceObjects[page]!;

        currentPage.Array[pageIndex] = new SpaceObject(id, pos, vel, rot, mass) { isValid = true };
        currentPage.slotsTaken++;

        objectIdToIndex.Add(id, targetIndex);

        return ref currentPage.Array[pageIndex];
    }

    public ref SpaceObject GetSpaceObjectById(ulong id)
    {
        if (id != 0 && objectIdToIndex.TryGetValue(id, out int index))
        {
            return ref GetSpaceObjectByIndex(index);
        }
        return ref invalidObject;
    }


    // Returns -1 if object doesnt exists
    public int GetSpaceObjectIndexById(ulong id)
    {
        if (objectIdToIndex.TryGetValue(id, out int index))
        {
            return index;
        }
        return -1;
    }

    // Keep (objectId, parentId) connection for ONLY the next Tick. Is cleared after NextTick.
    // Objects with no Parent will just be pointing to 0 (invalid object)
    private readonly Dictionary<ulong, ulong> deletedObjectIdToParentId = new(16);

    // Non-Thread Safe!
    public void RemoveSpaceObjectById(ulong id)
    {
        if (objectIdToIndex.TryGetValue(id, out int index))
        {
            // Note: Because we FOUND the id of the SpaceObject, we KNOW that is must exists
            int page = index / PAGE_SIZE;
            int pageIndex = index % PAGE_SIZE;

            ArrayPage<SpaceObject> currentPage = spaceObjects[page]!;

            // Safe objects parent id to deletedObjectIdToParentId Dict
            deletedObjectIdToParentId.Add(id, currentPage.Array[pageIndex].parentId);

            currentPage.Array[pageIndex].isValid = false;

            indexQueue.Recycle(index);
            objectIdToIndex.Remove(id);

            currentPage.slotsTaken--;
        }
        else logger.Error($"Tried to remove SpaceObject with id {id}, but it doesnt exist");
    }

    // Non-thread safe!
    private void Cleanup()
    {
        // Nullize unsued pages
        for (int i = 0; i < spaceObjects.Count; i++)
        {
            if (
                spaceObjects[i] != null &&
                spaceObjects[i]!.slotsTaken == 0
            ) spaceObjects[i] = null;
        }

        // Remove trailing null entries without shifting occupied pages.
        // Recycled indices remain valid because IndexQueue always
        // returns the smallest available index first.
        while ((spaceObjects.Count > 0) && (spaceObjects[^1] == null))
        {
            spaceObjects.RemoveAt(spaceObjects.Count - 1);
        }
    }



    // Warning: Requesting will override content of earlier requested output list! (Thread-Safe)
    // Will return null if there is no new data.
    public List<List<SpaceObjectOutput>>? RequestSpaceObjectOutput() {
        lock (spaceObjectOutputsLock)
        {
            if (!newOutputAvailable) return null;

            (spaceObjectOutputsBufferCurrent, spaceObjectOutputsBufferRequested) =
                (spaceObjectOutputsBufferRequested, spaceObjectOutputsBufferCurrent);

            // Clear current
            foreach (List<SpaceObjectOutput> item in spaceObjectOutputsBufferCurrent) item.Clear();
            newOutputAvailable = false;

            return spaceObjectOutputsBufferRequested;
        }
    }

    public void DoTick(double dt)
    {

        double simTime = PassedTicks * dt;

        Parallel.ForEach(spaceObjects, page =>
        {
            if (page == null) return;
            if (page.slotsTaken == 0) return;

            for (int i = 0; i < page.Array.Length; i++)
            {
                if (!page.Array[i].isValid) continue;

                ref SpaceObject current = ref page.Array[i];

                // Remove invalid parent references
                if (current.parentIsInvalid) page.Array[i].RemoveParent(ref invalidObject, logger); // Safe cause no parent-lookups in this phase

                // Check if there are gaps in parent chain. Try to fix it, if not possible. Sets tags according to result
                current.parentTreeWasChanged = false; // reset the old flag
                current.PreTickSafedParentVelocity = current.SafedParentVelocity; // Store for future calculation
                if (current.parentId != 0 && !GetSpaceObjectById(current.parentId).isValid)
                {
                    if (TryFindHigherChainedParentId(current.parentId, out ulong foundId))
                    {
                        current.parentId = foundId;
                        current.isParentPlanet = GetSpaceObjectById(foundId).isPlanet;
                        current.parentTreeWasChanged = true;
                    }
                    else current.parentIsInvalid = true;
                }

                page.Array[i].DynamicPhysicsStep_CalcNext(dt, simTime);
            }
        });

        // Validate output-buffer sizes (Only resize BufferNext, because others could cause race conditions)
        while (spaceObjectOutputsBufferNext.Count < spaceObjects.Count)
            spaceObjectOutputsBufferNext.Add(new(PAGE_SIZE));

        // Calculate step
        Parallel.For(0, spaceObjects.Count, index =>
        {

            ArrayPage<SpaceObject>? page = spaceObjects[index];

            if (page == null) return;
            if (page.slotsTaken == 0) return;

            for (int i = 0; i < page.Array.Length; i++)
            {
                if (!page.Array[i].isValid) continue;

                ref SpaceObject current = ref page.Array[i];

                // Get currents parent. Is safe of invalidParents
                // Also apply currents calculated phyical values
                // Promise that there arent gapred parent
                CollectParentData(ref current, page.parentsDeltaDataList);

                current.DynamicPhysicsStep_Apply(page.parentsDeltaDataList);
                current.UpdateRelativePosition(Vector3d.Zero); // DEBUG: Zero for now, later player pos (or cam pos)

                // Node: Page-Index = BufferList-Index
                spaceObjectOutputsBufferNext[index].Add(new SpaceObjectOutput(current.Id, current.RelativePosition, current.Rotation));
            }
        });

        deletedObjectIdToParentId.Clear(); // Data isnt needed anymore

        // Switch buffers
        lock (spaceObjectOutputsLock)
        {
            (spaceObjectOutputsBufferCurrent, spaceObjectOutputsBufferNext)
                = (spaceObjectOutputsBufferNext, spaceObjectOutputsBufferCurrent);

            newOutputAvailable = true;
        }
        foreach (List<SpaceObjectOutput> item in spaceObjectOutputsBufferNext) item.Clear();


        PassedTicks++;
        //logger.Info($"Passed Tick, total: {PassedTicks}");
    }


    // Known limitation:
    // Parent deletions in consecutive simulation ticks may result
    // in incorrect inherited velocities due to stale velocity caches.
    //
    // Multiple deletions within the same tick are supported.
    // At least one deletion-free simulation tick must occur
    // between ticks containing parent deletions.

    // Works its way through all targets upper parents and adds their deltas into the list.
    // Fully clears and inserts data into parentsDeltaDataList
    // Also updates the SafedParentVelocity field in SpaceObjects that have a parent
    // Warning: Not infity loop safe! (Back to target references e.g.)
    // Warning: Only use this with a promise that parent chain doesnt have gaps!
    private void CollectParentData(
        ref SpaceObject target,
        List<(Vector3d positionDelta, Quaternion rotationDelta)> parentsDeltaDataList)
    {
        parentsDeltaDataList.Clear();

        Vector3d oldTargetParentVelocity = Vector3d.Zero; // Global
        Vector3d newTargetParentVelocity = Vector3d.Zero; // Global

        bool totalParentTreeWasChanged = target.parentTreeWasChanged; // currently unsued. May used for limitation fix


        scoped ref SpaceObject current = ref target;
        while (current.isValid && current.parentId != 0 && !current.parentIsInvalid)
        {
            // We know that this parent is valid, because of the parentIsInvalid flag
            current = ref GetSpaceObjectById(current.parentId);
            totalParentTreeWasChanged = current.parentTreeWasChanged || totalParentTreeWasChanged;

            // Only add deltaData if not planet, but keep the loop going (planet could have a non planet parent)
            if (!current.isPlanet)
            {
                parentsDeltaDataList.Add(
                    (current.PositionDelta, current.RotationDelta)
                );

                // Add up velocites from non parent planets to target (NextVelcoity wont be changed in second Tick step)
                oldTargetParentVelocity += current.PreTickVelocity;
                newTargetParentVelocity += current.NextVelocity;
            }
        }


        // Calculate Gap Velocity if there is a leading gap
        // When parentTreeWasChanged, so we got a leading gap. That means, the NEXT object is the FIRST AFTER the gap.
        // So with the nexsts datas, we can calculate all missing velocity from the gap
        Vector3d restoredGapVelocity = Vector3d.Zero; // Local (only leading gap) (unimportend of !parentTreeWasChanged)
        if (target.parentTreeWasChanged &&
            !target.parentIsInvalid &&
            target.parentId != 0)
        {
            ref SpaceObject parent = ref GetSpaceObjectById(target.parentId);

            restoredGapVelocity =
                target.PreTickSafedParentVelocity
                - parent.PreTickSafedParentVelocity;

            if (!parent.isPlanet)
                restoredGapVelocity -= parent.PreTickVelocity;
        }

        // Known limitation:
        // Consecutive parent deletions within adjacent simulation ticks
        // may cause incorrect inherited velocity due to stale cached data.
        if (!target.parentIsInvalid && !target.parentTreeWasChanged) target.SafedParentVelocity = newTargetParentVelocity;
        else
        {
            Vector3d extractedInvalidParentVelocity = target.SafedParentVelocity - oldTargetParentVelocity;
            target.SafedParentVelocity = newTargetParentVelocity + extractedInvalidParentVelocity;

            // Add lost velocity from removed parents if parentTreeWasChanged was changed
            if(target.parentTreeWasChanged) target.NextVelcoityParentFix += restoredGapVelocity;
        }
    }

    // Trys to find a higher parent id in a gaped parent chain. If not succesfull, return false
    private bool TryFindHigherChainedParentId(ulong deadParentId, out ulong foundParentId) {
        if (deletedObjectIdToParentId.TryGetValue(deadParentId, out ulong foundId))
        {
            foundParentId = foundId;
            if (foundId == 0) return false;

            if (GetSpaceObjectById(foundId).isValid) return true;
            else return TryFindHigherChainedParentId(foundId, out foundParentId);
        }
        else
        {
            foundParentId = 0;
            return false;
        }
    }

    // ================= TESTS =================
    // Tests generated by OpenAI Codex.

    private const double TestTickDuration = 0.1;
    private const double TestPhysicsTolerance = 1e-9;
    private const int LargeTestObjectCount = 100_000;

    [OrbitumTest("Simulation - Object lifecycle and lookup")]
    private static void TestObjectLifecycle()
    {
        Simulation simulation = new(new TestNoOpLogger());
        Assert.Equal(-1, simulation.GetSpaceObjectIndexById(1));
        Assert.IsFalse(simulation.GetSpaceObjectById(1).isValid);
        Assert.IsFalse(simulation.GetSpaceObjectByIndex(0).isValid);
        simulation.RemoveSpaceObjectById(1);

        Vector3d position = new(12, -3, 5);
        Vector3d velocity = new(-2, 4, 1);
        Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.2f, -0.5f, 0.1f);
        ref SpaceObject first = ref simulation.AddSpaceObjet(position, velocity, rotation, 37.5);
        Assert.Equal(1UL, first.Id);
        Assert.IsTrue(first.isValid);
        Assert.ApproximatelyEqual(position, first.Position);
        Assert.ApproximatelyEqual(velocity, first.Velocity);
        Assert.Equal(rotation, first.Rotation);
        Assert.Equal(37.5, first.Mass);

        Assert.Equal(2UL, AddStationaryTestObject(simulation));
        Assert.Equal(0, simulation.GetSpaceObjectIndexById(1));
        Assert.Equal(1, simulation.GetSpaceObjectIndexById(2));
        Assert.IsTrue(Unsafe.AreSame(ref first, ref simulation.GetSpaceObjectById(1)));
        Assert.IsTrue(Unsafe.AreSame(ref first, ref simulation.GetSpaceObjectByIndex(0)));
        Assert.IsFalse(simulation.GetSpaceObjectByIndex(2).isValid);
        Assert.IsFalse(simulation.GetSpaceObjectByIndex(PAGE_SIZE).isValid);
        Assert.Equal(2, simulation.spaceObjects[0]!.slotsTaken);

        simulation.RemoveSpaceObjectById(1);
        simulation.RemoveSpaceObjectById(1);
        Assert.IsFalse(simulation.GetSpaceObjectByIndex(0).isValid);
        Assert.IsFalse(simulation.GetSpaceObjectById(1).isValid);
        Assert.Equal(-1, simulation.GetSpaceObjectIndexById(1));
        Assert.IsTrue(simulation.GetSpaceObjectById(2).isValid);
        Assert.Equal(1, simulation.spaceObjects[0]!.slotsTaken);

        Assert.Equal(3UL, AddStationaryTestObject(simulation));
        Assert.Equal(4UL, AddStationaryTestObject(simulation));
        Assert.Equal(0, simulation.GetSpaceObjectIndexById(3));
        Assert.Equal(2, simulation.GetSpaceObjectIndexById(4));
        Assert.Equal(3UL, simulation.GetSpaceObjectByIndex(0).Id);
        Assert.IsTrue(simulation.GetSpaceObjectByIndex(0).isValid);
        Assert.IsFalse(simulation.GetSpaceObjectById(1).isValid);
        Assert.Equal(3, simulation.spaceObjects[0]!.slotsTaken);
    }

    [OrbitumTest("Simulation - Page capacity and recycled index order")]
    private static void TestPageCapacityAndRecycledIndices()
    {
        Simulation simulation = new(new TestNoOpLogger());
        for (int i = 0; i < PAGE_SIZE; i++)
            AddStationaryTestObject(simulation);

        Assert.Equal(1, simulation.spaceObjects.Count);
        Assert.Equal(PAGE_SIZE, simulation.spaceObjects[0]!.slotsTaken);

        ulong firstIdOnSecondPage = AddStationaryTestObject(simulation);
        Assert.Equal(2, simulation.spaceObjects.Count);
        Assert.Equal(1, simulation.spaceObjects[1]!.slotsTaken);
        Assert.Equal(PAGE_SIZE, simulation.GetSpaceObjectIndexById(firstIdOnSecondPage));

        for (int i = PAGE_SIZE + 1; i <= 2 * PAGE_SIZE; i++)
            AddStationaryTestObject(simulation);

        Assert.Equal(3, simulation.spaceObjects.Count);
        Assert.Equal(PAGE_SIZE, simulation.spaceObjects[1]!.slotsTaken);
        Assert.Equal(1, simulation.spaceObjects[2]!.slotsTaken);

        int[] removalOrder = [2 * PAGE_SIZE, PAGE_SIZE + 1, 0, PAGE_SIZE - 1];
        foreach (int index in removalOrder)
            simulation.RemoveSpaceObjectById(simulation.GetSpaceObjectByIndex(index).Id);

        Assert.Equal(PAGE_SIZE - 2, simulation.spaceObjects[0]!.slotsTaken);
        Assert.Equal(PAGE_SIZE - 1, simulation.spaceObjects[1]!.slotsTaken);
        Assert.Equal(0, simulation.spaceObjects[2]!.slotsTaken);

        int[] expectedReuseOrder = [0, PAGE_SIZE - 1, PAGE_SIZE + 1, 2 * PAGE_SIZE];
        ulong expectedId = 2 * PAGE_SIZE + 2;
        foreach (int index in expectedReuseOrder)
        {
            ulong id = AddStationaryTestObject(simulation);
            Assert.Equal(expectedId++, id);
            Assert.Equal(index, simulation.GetSpaceObjectIndexById(id));
        }

        Assert.Equal(3, simulation.spaceObjects.Count);
        Assert.Equal(PAGE_SIZE, simulation.spaceObjects[0]!.slotsTaken);
        Assert.Equal(PAGE_SIZE, simulation.spaceObjects[1]!.slotsTaken);
        Assert.Equal(1, simulation.spaceObjects[2]!.slotsTaken);
    }

    [OrbitumTest("Simulation - Cleanup preserves live pages and recycles released pages")]
    private static void TestCleanupAndPageRecycling()
    {
        Simulation simulation = new(new TestNoOpLogger());
        for (int i = 0; i <= 4 * PAGE_SIZE; i++)
            AddStationaryTestObject(simulation);

        ArrayPage<SpaceObject>? firstPage = simulation.spaceObjects[0];
        ArrayPage<SpaceObject>? middlePage = simulation.spaceObjects[1];
        ArrayPage<SpaceObject>? survivingPage = simulation.spaceObjects[2];
        ArrayPage<SpaceObject>? trailingPage = simulation.spaceObjects[3];
        ulong survivingId = simulation.GetSpaceObjectByIndex(2 * PAGE_SIZE).Id;
        RemoveTestObjects(simulation, PAGE_SIZE, PAGE_SIZE);
        RemoveTestObjects(simulation, 3 * PAGE_SIZE, PAGE_SIZE + 1);

        simulation.Cleanup();
        simulation.Cleanup();

        Assert.Equal(3, simulation.spaceObjects.Count);
        Assert.IsTrue(ReferenceEquals(firstPage, simulation.spaceObjects[0]));
        Assert.IsTrue(simulation.spaceObjects[1] is null);
        Assert.IsTrue(ReferenceEquals(survivingPage, simulation.spaceObjects[2]));
        Assert.Equal(2 * PAGE_SIZE, simulation.GetSpaceObjectIndexById(survivingId));
        Assert.IsTrue(simulation.GetSpaceObjectById(survivingId).isValid);
        Assert.IsFalse(simulation.GetSpaceObjectByIndex(PAGE_SIZE).isValid);
        Assert.IsFalse(simulation.GetSpaceObjectByIndex(4 * PAGE_SIZE).isValid);

        for (int i = 0; i < PAGE_SIZE; i++)
        {
            ulong id = AddStationaryTestObject(simulation);
            Assert.Equal(PAGE_SIZE + i, simulation.GetSpaceObjectIndexById(id));
        }

        Assert.Equal(3, simulation.spaceObjects.Count);
        Assert.IsFalse(ReferenceEquals(middlePage, simulation.spaceObjects[1]));
        Assert.Equal(PAGE_SIZE, simulation.spaceObjects[1]!.slotsTaken);

        ulong newTrailingId = AddStationaryTestObject(simulation);
        Assert.Equal(3 * PAGE_SIZE, simulation.GetSpaceObjectIndexById(newTrailingId));
        Assert.Equal(4, simulation.spaceObjects.Count);
        Assert.IsFalse(ReferenceEquals(trailingPage, simulation.spaceObjects[3]));
        Assert.Equal(1, simulation.spaceObjects[3]!.slotsTaken);

        RemoveTestObjects(simulation, 0, 3 * PAGE_SIZE + 1);
        simulation.Cleanup();
        Assert.Equal(0, simulation.spaceObjects.Count);

        ulong firstIdAfterCleanup = AddStationaryTestObject(simulation);
        Assert.Equal(newTrailingId + 1, firstIdAfterCleanup);
        Assert.Equal(0, simulation.GetSpaceObjectIndexById(firstIdAfterCleanup));
        Assert.Equal(1, simulation.spaceObjects.Count);
        Assert.Equal(1, simulation.spaceObjects[0]!.slotsTaken);
    }

    [OrbitumTest("Simulation - Empty ticks publish consumable snapshots")]
    private static void TestEmptyTicksAndOutput()
    {
        Simulation simulation = new(new TestNoOpLogger());
        Assert.Equal(0UL, simulation.PassedTicks);
        Assert.IsTrue(simulation.RequestSpaceObjectOutput() is null);

        for (ulong tick = 1; tick <= 2; tick++)
        {
            simulation.DoTick(TestTickDuration);
            Assert.Equal(tick, simulation.PassedTicks);
            Assert.Equal(0, RequestTestSnapshot(simulation).Count);
            Assert.IsTrue(simulation.RequestSpaceObjectOutput() is null);
        }
    }

    [OrbitumTest("Simulation - Ticks skip invalid slots, empty pages and missing pages")]
    private static void TestTickSkipsUnoccupiedStorage()
    {
        Simulation simulation = new(new TestNoOpLogger());
        Vector3d position = new(10, -5, 2);
        Vector3d velocity = new(4, 2, -6);
        Vector3d acceleration = new(2, -4, 8);
        for (int i = 0; i <= 3 * PAGE_SIZE; i++)
            simulation.AddSpaceObjet(position, velocity, Quaternion.Identity, 1).Acceleration = acceleration;

        RemoveTestObjects(simulation, PAGE_SIZE, PAGE_SIZE);
        simulation.Cleanup();
        Assert.IsTrue(simulation.spaceObjects[1] is null);
        RemoveTestObjects(simulation, 2 * PAGE_SIZE, PAGE_SIZE);
        Assert.Equal(0, simulation.spaceObjects[2]!.slotsTaken);
        RemoveTestObjects(simulation, 1, PAGE_SIZE - 1);

        simulation.DoTick(0.5);
        Assert.Equal(1UL, simulation.PassedTicks);

        foreach (int index in new[] { 0, 3 * PAGE_SIZE })
        {
            ref SpaceObject obj = ref simulation.GetSpaceObjectByIndex(index);
            Assert.IsTrue(obj.isValid);
            Assert.ApproximatelyEqual(new Vector3d(12.25, -4.5, 0), obj.Position);
            Assert.ApproximatelyEqual(new Vector3d(5, 0, -2), obj.Velocity);
        }

        foreach (int index in new[] { 1, 2 * PAGE_SIZE })
        {
            ref SpaceObject obj = ref simulation.GetSpaceObjectByIndex(index);
            Assert.IsFalse(obj.isValid);
            Assert.ApproximatelyEqual(position, obj.Position);
            Assert.ApproximatelyEqual(velocity, obj.Velocity);
            Assert.ApproximatelyEqual(acceleration, obj.Acceleration);
        }

        List<List<SpaceObjectOutput>> snapshot = RequestTestSnapshot(simulation);
        Assert.Equal(4, snapshot.Count);
        Assert.Equal(0, snapshot[1].Count);
        Assert.Equal(0, snapshot[2].Count);
        Assert.Equal(1, snapshot[0].Count);
        Assert.Equal(1, snapshot[3].Count);
        Assert.Equal(1UL, snapshot[0][0].Id);
        Assert.Equal(3 * PAGE_SIZE + 1UL, snapshot[3][0].Id);
    }

    [OrbitumTest("Simulation - Held snapshot survives ticks and next request gets the latest")]
    private static void TestSnapshotOwnershipAndLatestTick()
    {
        Simulation simulation = new(new TestNoOpLogger());
        Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.3f, 0.5f, -0.4f);
        ulong id = simulation.AddSpaceObjet(
            new Vector3d(1, -3, 5), new Vector3d(2, 4, -6), rotation, 10).Id;
        Assert.IsTrue(simulation.RequestSpaceObjectOutput() is null);

        simulation.DoTick(0.5);
        List<List<SpaceObjectOutput>> held = RequestTestSnapshot(simulation);
        Assert.IsTrue(simulation.RequestSpaceObjectOutput() is null);
        Vector3d firstPosition = new(2, -1, 2);
        AssertSingleTestOutput(held, id, firstPosition, rotation);

        for (int i = 0; i < 4; i++)
        {
            simulation.DoTick(0.5);
            AssertSingleTestOutput(held, id, firstPosition, rotation);
        }

        // A successful request releases the previously held buffer.
        List<List<SpaceObjectOutput>> latest = RequestTestSnapshot(simulation);
        AssertSingleTestOutput(latest, id, new Vector3d(6, 7, -10), rotation);
        Assert.Equal(5UL, simulation.PassedTicks);
        Assert.IsTrue(simulation.RequestSpaceObjectOutput() is null);
    }

    [OrbitumTest("Simulation - Triple buffers grow and reuse their page lists")]
    private static void TestOutputBufferGrowthAndReuse()
    {
        Simulation simulation = new(new TestNoOpLogger());
        AddStationaryTestObject(simulation);
        List<List<SpaceObjectOutput>>[] buffers = new List<List<SpaceObjectOutput>>[3];
        List<SpaceObjectOutput>[] firstPageLists = new List<SpaceObjectOutput>[3];
        List<SpaceObjectOutput>[] secondPageLists = new List<SpaceObjectOutput>[3];

        for (int i = 0; i < buffers.Length; i++)
        {
            simulation.DoTick(TestTickDuration);
            var snapshot = RequestTestSnapshot(simulation);
            buffers[i] = snapshot;
            Assert.Equal(1, snapshot.Count);
            firstPageLists[i] = snapshot[0];
            Assert.Equal(1, firstPageLists[i].Count);
        }
        Assert.Equal(3, buffers.Distinct().Count());
        Assert.Equal(3, firstPageLists.Distinct().Count());

        for (int i = 0; i < PAGE_SIZE; i++)
            AddStationaryTestObject(simulation);

        // The last requested buffer remains owned by the reader during the first growth tick.
        simulation.DoTick(TestTickDuration);
        Assert.Equal(1, buffers[^1].Count);
        Assert.Equal(1, firstPageLists[^1].Count);

        for (int i = 0; i < 2 * buffers.Length; i++)
        {
            if (i > 0) simulation.DoTick(TestTickDuration);
            var snapshot = RequestTestSnapshot(simulation);
            int bufferIndex = i % buffers.Length;
            Assert.IsTrue(ReferenceEquals(buffers[bufferIndex], snapshot));
            Assert.Equal(2, snapshot.Count);
            Assert.IsTrue(ReferenceEquals(firstPageLists[bufferIndex], snapshot[0]));
            Assert.Equal(PAGE_SIZE, snapshot[0].Count);
            Assert.Equal(1, snapshot[1].Count);
            Assert.Equal(PAGE_SIZE + 1UL, snapshot[1][0].Id);

            if (i < buffers.Length) secondPageLists[bufferIndex] = snapshot[1];
            else Assert.IsTrue(ReferenceEquals(secondPageLists[bufferIndex], snapshot[1]));
        }
        Assert.Equal(3, secondPageLists.Distinct().Count());
    }

    [OrbitumTest("Simulation - Snapshots drop removed objects through cleanup and recycling")]
    private static void TestOutputAfterRemovalAndRecycling()
    {
        Simulation simulation = new(new TestNoOpLogger());
        for (int i = 0; i <= PAGE_SIZE; i++)
            AddStationaryTestObject(simulation);

        ulong[] originalIds = Enumerable.Range(1, PAGE_SIZE + 1).Select(id => (ulong)id).ToArray();
        // Publish the full population through each of the three buffers.
        for (int i = 0; i < 3; i++)
        {
            simulation.DoTick(TestTickDuration);
            AssertSnapshotIds(RequestTestSnapshot(simulation), originalIds);
        }

        ulong[] remainingIds = [1];
        RemoveTestObjects(simulation, 1, PAGE_SIZE);
        simulation.DoTick(TestTickDuration);
        AssertSnapshotIds(RequestTestSnapshot(simulation), remainingIds);

        simulation.Cleanup();
        Assert.Equal(1, simulation.spaceObjects.Count);
        for (int i = 0; i < 3; i++)
        {
            simulation.DoTick(TestTickDuration);
            AssertSnapshotIds(RequestTestSnapshot(simulation), remainingIds);
        }

        ulong[] expectedIds = new ulong[PAGE_SIZE + 1];
        expectedIds[0] = 1;
        for (int i = 1; i <= PAGE_SIZE; i++)
        {
            ulong id = AddStationaryTestObject(simulation);
            Assert.Equal((ulong)(PAGE_SIZE + 1 + i), id);
            expectedIds[i] = id;
        }

        simulation.DoTick(TestTickDuration);
        AssertSnapshotIds(RequestTestSnapshot(simulation), expectedIds);

        RemoveTestObjects(simulation, 0, PAGE_SIZE + 1);
        simulation.Cleanup();
        simulation.DoTick(TestTickDuration);
        AssertSnapshotIds(RequestTestSnapshot(simulation), Array.Empty<ulong>());
    }

    [OrbitumTest("Simulation - Analytic motion and snapshots for 1,000 objects", timeoutMs: 30_000)]
    private static void TestGeneratedMotion()
    {
        const int tickCount = 8;
        Simulation simulation = new(new TestNoOpLogger());
        TestInitialState[] initialStates = PopulateGeneratedTestObjects(simulation, 1_000);

        for (int tick = 1; tick <= tickCount; tick++)
        {
            ApplyGeneratedTestAccelerations(simulation, initialStates);
            simulation.DoTick(TestTickDuration);
            Assert.Equal((ulong)tick, simulation.PassedTicks);
            AssertGeneratedStateAndOutput(simulation, initialStates, tick * TestTickDuration);
        }
    }

    [OrbitumTest("Simulation - Correctness for 100,000 objects", timeoutMs: 120_000)]
    private static void TestLargePopulationCorrectness()
    {
        Simulation simulation = new(new TestNoOpLogger());
        TestInitialState[] initialStates = PopulateGeneratedTestObjects(simulation, LargeTestObjectCount);
        ApplyGeneratedTestAccelerations(simulation, initialStates);

        simulation.DoTick(TestTickDuration);

        Assert.Equal(1UL, simulation.PassedTicks);
        AssertGeneratedStateAndOutput(simulation, initialStates, TestTickDuration);
    }

    [OrbitumTest("Simulation - Tick performance for 100,000 objects", timeoutMs: 120_000, isBenchmark: true, repeat: 5)]
    private static void TestLargePopulationPerformance()
    {
        const int warmupTicks = 50;
        const int measuredTicks = 100;
        Simulation simulation = new(new TestNoOpLogger());
        TestInitialState[] initialStates = PopulateGeneratedTestObjects(simulation, LargeTestObjectCount);

        // Request each snapshot so the warmup allocates page lists in all three buffers.
        for (int i = 0; i < warmupTicks; i++)
        {
            ApplyGeneratedTestAccelerations(simulation, initialStates);
            simulation.DoTick(TestTickDuration);
            simulation.RequestSpaceObjectOutput();
        }

        Stopwatch stopwatch = new();
        for (int i = 0; i < measuredTicks; i++)
        {
            ApplyGeneratedTestAccelerations(simulation, initialStates);
            stopwatch.Start();
            simulation.DoTick(TestTickDuration);
            stopwatch.Stop();

            int updatedObjects = RequestTestSnapshot(simulation).Sum(page => page.Count);
            Assert.Equal(LargeTestObjectCount, updatedObjects);
        }

        Assert.Equal((ulong)(warmupTicks + measuredTicks), simulation.PassedTicks);
        double averageMs = stopwatch.Elapsed.TotalMilliseconds / measuredTicks;
        double theoreticalTps = measuredTicks / stopwatch.Elapsed.TotalSeconds;
        TestRunner.Logger.Info(
            $"Simulation - {LargeTestObjectCount:N0} objects per tick, averaged over {measuredTicks} ticks: " +
            $"{averageMs:F3} ms per tick ({theoreticalTps:F1} theoretical TPS).");
    }

    private static ulong AddStationaryTestObject(Simulation simulation)
        => simulation.AddSpaceObjet(Vector3d.Zero, Vector3d.Zero, Quaternion.Identity, 1).Id;

    private static void RemoveTestObjects(Simulation simulation, int firstIndex, int count)
    {
        for (int index = firstIndex; index < firstIndex + count; index++)
            simulation.RemoveSpaceObjectById(simulation.GetSpaceObjectByIndex(index).Id);
    }

    private static List<List<SpaceObjectOutput>> RequestTestSnapshot(Simulation simulation)
    {
        List<List<SpaceObjectOutput>>? snapshot = simulation.RequestSpaceObjectOutput();
        Assert.IsTrue(snapshot is not null);
        return snapshot!;
    }

    private static void AssertSnapshotIds(List<List<SpaceObjectOutput>> snapshot, IEnumerable<ulong> ids)
    {
        HashSet<ulong> remainingIds = new(ids);
        foreach (List<SpaceObjectOutput> page in snapshot)
            foreach (SpaceObjectOutput output in page)
                Assert.IsTrue(remainingIds.Remove(output.Id));

        Assert.Equal(0, remainingIds.Count);
    }

    private readonly record struct TestInitialState(
        Vector3d Position, Vector3d Velocity, Vector3d Acceleration, Quaternion Rotation, double Mass);

    private static TestInitialState[] PopulateGeneratedTestObjects(Simulation simulation, int count)
    {
        TestInitialState[] initialStates = new TestInitialState[count];
        for (int i = 0; i < count; i++)
        {
            TestInitialState initial = new(
                new Vector3d(i * 0.125 - 60, (i % 113 - 56) * 0.375, (i % 97 - 48) * 0.625),
                new Vector3d(1 + i % 31 * 0.2, (i % 43 - 21) * 0.31, (i % 59 - 29) * 0.21),
                new Vector3d(0.17 + i % 13 * 0.12, (i % 19 - 9) * 0.09, (i % 23 - 11) * 0.07),
                Quaternion.CreateFromYawPitchRoll(i % 29 * 0.07f, i % 37 * -0.03f, i % 41 * 0.05f),
                5 + i * 0.125);
            initialStates[i] = initial;
            simulation.AddSpaceObjet(initial.Position, initial.Velocity, initial.Rotation, initial.Mass);
        }
        return initialStates;
    }

    private static void ApplyGeneratedTestAccelerations(Simulation simulation, TestInitialState[] initialStates)
    {
        // SpaceObject clears acceleration during each tick.
        for (int i = 0; i < initialStates.Length; i++)
            simulation.GetSpaceObjectByIndex(i).Acceleration = initialStates[i].Acceleration;
    }

    private static void AssertGeneratedStateAndOutput(
        Simulation simulation, TestInitialState[] initialStates, double elapsed)
    {
        for (int i = 0; i < initialStates.Length; i++)
        {
            ulong expectedId = (ulong)i + 1;
            TestInitialState initial = initialStates[i];
            ref SpaceObject obj = ref simulation.GetSpaceObjectByIndex(i);

            Assert.IsTrue(obj.isValid);
            Assert.Equal(expectedId, obj.Id);
            Assert.Equal(i, simulation.GetSpaceObjectIndexById(expectedId));
            Assert.Equal(initial.Mass, obj.Mass);
            Assert.Equal(initial.Rotation, obj.Rotation);
            Assert.ApproximatelyEqual(ExpectedTestPosition(initial, elapsed), obj.Position, TestPhysicsTolerance);
            Assert.ApproximatelyEqual(
                initial.Velocity + elapsed * initial.Acceleration, obj.Velocity, TestPhysicsTolerance);
        }

        bool[] seen = new bool[initialStates.Length];
        int outputCount = 0;
        foreach (List<SpaceObjectOutput> page in RequestTestSnapshot(simulation))
        {
            foreach (SpaceObjectOutput output in page)
            {
                Assert.IsTrue(output.Id > 0 && output.Id <= (ulong)initialStates.Length);
                int index = (int)(output.Id - 1);
                Assert.IsFalse(seen[index]);
                seen[index] = true;
                outputCount++;

                TestInitialState initial = initialStates[index];
                AssertTestOutputValues(ExpectedTestPosition(initial, elapsed), initial.Rotation, output);
            }
        }
        Assert.Equal(initialStates.Length, outputCount);
    }

    private static Vector3d ExpectedTestPosition(TestInitialState initial, double elapsed)
        // Evaluate the constant-acceleration equation from the original state at total elapsed time.
        => initial.Position + elapsed * initial.Velocity + (elapsed * elapsed / 2) * initial.Acceleration;

    private static void AssertSingleTestOutput(
        List<List<SpaceObjectOutput>> snapshot, ulong id, Vector3d position, Quaternion rotation)
    {
        Assert.Equal(1, snapshot.Count);
        Assert.Equal(1, snapshot[0].Count);
        SpaceObjectOutput output = snapshot[0][0];
        Assert.Equal(id, output.Id);
        AssertTestOutputValues(position, rotation, output);
    }

    private static void AssertTestOutputValues(Vector3d position, Quaternion rotation, SpaceObjectOutput output)
    {
        Assert.Equal(rotation, output.Rotation);
        AssertTestOutputCoordinate(position.x, output.RelativePosition.x);
        AssertTestOutputCoordinate(position.y, output.RelativePosition.y);
        AssertTestOutputCoordinate(position.z, output.RelativePosition.z);
    }

    private static void AssertTestOutputCoordinate(double expected, float actual)
    {
        // Account for single-precision rounding when projecting the position into the snapshot.
        double tolerance = Math.Max(1e-6, Math.Abs(expected) * 1e-7);
        Assert.ApproximatelyEqual(expected, actual, tolerance);
    }
}
