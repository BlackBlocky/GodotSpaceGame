namespace Orbitum.Simulation;

using System.Collections.Generic;

class IndexQueue {
    private int nextIndex = 0;
    private readonly PriorityQueue<int, int> recycledIndices = new(1024);

    public int GetIndex()
    {
        if (recycledIndices.Count == 0) return nextIndex++;
        else return recycledIndices.Dequeue();
    }

    public void Recycle(int index) {
        recycledIndices.Enqueue(index, index);
    }

}
