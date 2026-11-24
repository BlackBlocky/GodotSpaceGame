using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using System.Numerics;

namespace Orbitum.Simulation;

public class Simulation(ILogger logger)
{
    // General notes:
    // - refs to SpaceObjects should not be safed in any way beyond a tick
    // - negative indicies are undefined behavior
    // - when recieveing a SpaceObject, ALWAYS check the isValid flag

    private readonly ILogger logger = logger;

    private ulong idCounter = 1;
    private const int PAGE_SIZE = 128;
    private readonly IndexQueue indexQueue = new();
    private readonly List<ArrayPage<SpaceObject>?> spaceObjects = new(1);
    private readonly Dictionary<ulong, int> objectIdToIndex = new(PAGE_SIZE);

    private SpaceObject invalidObject = default;
    private ref SpaceObject GetSpaceObjectByIndex(int index)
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

    // Non-Thread Safe!
    public void RemoveSpaceObjectById(ulong id) {
        if (objectIdToIndex.TryGetValue(id, out int index))
        {
            // Note: Because we FOUND the id of the SpaceObject, we KNOW that is must exists
            int page = index / PAGE_SIZE;
            int pageIndex = index % PAGE_SIZE;

            ArrayPage<SpaceObject> currentPage = spaceObjects[page]!;
            currentPage.Array[pageIndex].isValid = false;

            indexQueue.Recycle(index);
            objectIdToIndex.Remove(id);

            // Page cleanup
            // TODO: Delay release of empty pages until they have stayed empty for a configurable
            // interval. Run cleanup between ticks, and reset the empty timer when a page is reused.
            // Skip empty retained pages during updates to avoid allocation thrashing at page boundaries.
            currentPage.slotsTaken--;
            if (currentPage.slotsTaken == 0) spaceObjects[page] = null;

        }
        else logger.Error($"Tried to remove SpaceObject with id {id}, but it doesnt exist");
    }

}
