using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using System.Numerics;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Concurrent;
using System;

namespace Orbitum.Simulation;

public class Simulation(ILogger logger)
{
    // General notes:
    // - refs to SpaceObjects should not be safed in any way beyond a tick
    // - negative indicies are undefined behavior
    // - when recieveing a SpaceObject, ALWAYS check the isValid flag

    private readonly ILogger logger = logger;

    private ulong idCounter = 1;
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

    private SpaceObject invalidObject = default;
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
        if (objectIdToIndex.TryGetValue(id, out int index))
        {
            return ref GetSpaceObjectByIndex(index);
        }
        return ref invalidObject;
    }


    // Returns -1 if object doesnt exists
    public int GetSpaceObjectIndexById(ulong id) {
        if (objectIdToIndex.TryGetValue(id, out int index))
        {
            return index;
        }
        return -1;
    }

    // Non-Thread Safe!
    public void RemoveSpaceObjectById(ulong id)
    {
        if (objectIdToIndex.TryGetValue(id, out int index))
        {
            // Note: Because we FOUND the id of the SpaceObject, we KNOW that is must exists
            int page = index / PAGE_SIZE;
            int pageIndex = index % PAGE_SIZE;

            ArrayPage<SpaceObject> currentPage = spaceObjects[page]!;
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

    public void DoTick(double dt) {

        double simTime = PassedTicks * dt;

        Parallel.ForEach(spaceObjects, page =>
        {
            if (page == null) return;
            if (page.slotsTaken == 0) return;

            for (int i = 0; i < page.Array.Length; i++)
            {
                if (!page.Array[i].isValid) continue;
                page.Array[i].DynamicPhysicsStep_CalcNext(dt, simTime);
            }
        });

        // Validate output-buffer sizes (Only resize BufferNext, because others could cause race conditions)
        while (spaceObjectOutputsBufferNext.Count < spaceObjects.Count)
            spaceObjectOutputsBufferNext.Add(new(PAGE_SIZE));

        // Calculate step
        Parallel.For(0, spaceObjects.Count, index => {

            ArrayPage<SpaceObject>? page = spaceObjects[index];

            if (page == null) return;
            if (page.slotsTaken == 0) return;

            for (int i = 0; i < page.Array.Length; i++)
            {
                if (!page.Array[i].isValid) continue;

                ref SpaceObject current = ref page.Array[i];
                current.DynamicPhysicsStep_Apply();
                current.UpdateRelativePosition(Vector3d.Zero); // DEBUG: Zero for now, later player pos (or cam pos)

                // Node: Page-Index = BufferList-Index
                spaceObjectOutputsBufferNext[index].Add(new SpaceObjectOutput(current.Id, current.RelativePosition, current.Rotation));
            }
        });

        // Switch buffers
        lock (spaceObjectOutputsLock)
        {
            (spaceObjectOutputsBufferCurrent, spaceObjectOutputsBufferNext)
                = (spaceObjectOutputsBufferNext, spaceObjectOutputsBufferCurrent);

            newOutputAvailable = true;
        }
        foreach (List<SpaceObjectOutput> item in spaceObjectOutputsBufferNext) item.Clear();


        PassedTicks++;
        logger.Info($"Passed Tick, total: {PassedTicks}");


    }

}
