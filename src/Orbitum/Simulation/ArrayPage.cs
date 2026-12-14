using System.Collections.Generic;
using System.Numerics;

namespace Orbitum.Simulation;

class ArrayPage<T>(int pageSize) where T : unmanaged {
    public readonly T[] Array = new T[pageSize];
    public int PageSize => Array.Length;
    public int slotsTaken = 0; // Trusted to be used correcly

    // Used in Tick only be one thread that works on this Page. (Reusing list optimization)
    // Be careful: Only reuse this list in on thread!
    public readonly List<(Vector3d positionDelta, Quaternion rotationDelta)> parentsDeltaDataList = new(4);
}
