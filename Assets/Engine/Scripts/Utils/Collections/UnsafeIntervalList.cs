using System;
using System.Text;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Engine.Scripts.Utils.Collections{
    /// <summary>
    ///     Memory-efficient list of compressed intervals (similar to run-length encoding).
    ///     Stores sequences of identical values as nodes with cumulative end index. Enables O(log n) lookup via binary search.
    ///     Supports coalescing on Set to minimize fragmentation.
    /// </summary>
    [BurstCompile]
    public struct UnsafeIntervalList<T> where T : unmanaged, IEquatable<T>{
        /// <summary>
        ///     Internal node representing an interval with an exclusive cumulative end position.
        /// </summary>
        internal struct Node{
            public T Value;
            public int Count;

            public Node(T value, int count){
                Value = value;
                Count = count;
            }
        }

        private UnsafeList<Node> _internal;

        /// <summary>
        ///     Total decompressed length (sum of all interval lengths).
        /// </summary>
        public int Length;

        /// <summary>
        ///     Current number of compressed nodes.
        /// </summary>
        public int CompressedLength => _internal.Length;

        /// <summary>
        ///     Number of nodes allocated.
        /// </summary>
        internal int Capacity => _internal.Capacity;

        /// <summary>The allocator the node list was created with.</summary>
        internal Allocator Allocator => _internal.Allocator.ToAllocator;

        /// <summary>
        ///     Creates a new compressed list with the specified initial capacity.
        /// </summary>
        /// <param name="capacity">Initial number of nodes to allocate.</param>
        /// <param name="allocator">Allocator used for native memory.</param>
        public UnsafeIntervalList(int capacity, Allocator allocator){
            _internal = new UnsafeList<Node>(capacity, allocator);
            Length = 0;
        }

        /// <summary>
        ///     Disposes internal native memory.
        /// </summary>
        public void Dispose(){
            _internal.Dispose();
        }

        /// <summary>A copy of the list as it is, with no room to grow; the caller disposes it.</summary>
        internal readonly UnsafeIntervalList<T> Clone(Allocator allocator){
            UnsafeList<Node> nodes = new(_internal.Length, allocator);
            nodes.AddRangeNoResize(_internal);
            return new UnsafeIntervalList<T>{ _internal = nodes, Length = Length };
        }

        /// <summary>
        ///     Finds the node index for a decompressed index via binary search.
        /// </summary>
        /// <param name="index">The decompressed index to look up.</param>
        /// <returns>The internal node index containing the given value.</returns>
        public int NodeIndex(int index){
            return BinarySearch(index);
        }

        /// <summary>
        ///     Adds a new interval where the same value is repeated <paramref name="count" /> times.
        /// </summary>
        /// <param name="value">The value to store.</param>
        /// <param name="count">The number of repetitions.</param>
        public void AddInterval(T value, int count){
            if (count <= 0) return; // an empty run would be a zero-length node
            Length += count;

            // Extend the last run instead of adding a second node with the same value
            if (_internal.Length > 0 && _internal[_internal.Length - 1].Value.Equals(value)){
                Node last = _internal[_internal.Length - 1];
                last.Count = Length;
                _internal[_internal.Length - 1] = last;
                return;
            }

            _internal.Add(new Node(value, Length));
        }

        /// <summary>
        ///     Gets the value at a decompressed position. Complexity: O(log n).
        /// </summary>
        /// <param name="index">The decompressed index.</param>
        /// <returns>The value stored at the given index.</returns>
        /// <exception cref="IndexOutOfRangeException">Thrown when the index is out of range in Editor or Development builds.</exception>
        public T Get(int index){
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if ((uint)index >= (uint)Length)
                throw new IndexOutOfRangeException($"{index} is out of range for the given data of length {Length}");
#endif
            return _internal[BinarySearch(index)].Value;
        }

        /// <summary>
        ///     Sets the value at a decompressed position with coalescing logic. Complexity is typically O(log n).
        ///     Returns true if the value changed.
        /// </summary>
        /// <param name="index">The decompressed index.</param>
        /// <param name="value">The new value.</param>
        /// <returns>True if a change occurred.</returns>
        /// <exception cref="IndexOutOfRangeException">Thrown when the index is out of range in Editor or Development builds.</exception>
        public bool Set(int index, T value){
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if ((uint)index >= (uint)Length)
                throw new IndexOutOfRangeException($"{index} is out of range for the given data of length {Length}");
#endif

            int nodeIndex = BinarySearch(index);

            T current = _internal[nodeIndex].Value;
            if (current.Equals(value)) return false; // No Change

            (bool hasLeft, T leftItem, int leftNodeIndex) = LeftOf(index, nodeIndex);
            (bool hasRight, T rightItem, int rightNodeIndex) = RightOf(index, nodeIndex);

            bool eqLeft = hasLeft && value.Equals(leftItem);
            bool eqRight = hasRight && value.Equals(rightItem);

            // Nodes are returned by value, so we need to update them back in the array

            if (eqLeft && eqRight){
                // [X,A,X] -> [X,X,X]
                Node leftNode = _internal[leftNodeIndex];
                leftNode.Count = _internal[rightNodeIndex].Count;
                _internal[leftNodeIndex] = leftNode;
                _internal.RemoveRange(nodeIndex, 2);
            }
            else if (eqLeft){
                // [X,A,A,Y] -> [X,X,A,Y]
                Node leftNode = _internal[leftNodeIndex];
                Node node = _internal[nodeIndex];

                leftNode.Count++;
                _internal[leftNodeIndex] = leftNode;

                if (leftNode.Count == node.Count) _internal.RemoveRange(nodeIndex, 1); // [X,A,Y] -> [X,X,Y]
            }
            else if (eqRight){
                // [X,A,A,Y] -> [X,A,Y,Y]
                Node leftNode = leftNodeIndex >= 0 ? _internal[leftNodeIndex] : default;
                Node node = _internal[nodeIndex];

                node.Count--;
                _internal[nodeIndex] = node;

                // The node is empty when its end equals the previous end (0 for the first node), not only
                // when a left node exists. [A,Y] at index 0 -> [Y,Y]
                int previousEnd = leftNodeIndex >= 0 ? leftNode.Count : 0;
                if (node.Count == previousEnd) _internal.RemoveRange(nodeIndex, 1); // [X,A,Y] -> [X,Y,Y]
            }
            else{
                // No Coalesce
                bool eqCurrentLeft = hasLeft && current.Equals(leftItem);
                bool eqCurrentRight = hasRight && current.Equals(rightItem);

                if (eqCurrentLeft && eqCurrentRight){
                    // [X,X,X] -> [X,A,X]
                    _internal.InsertRange(nodeIndex, 2);

                    Node leftNode = _internal[nodeIndex];
                    Node node = _internal[nodeIndex + 1];
                    Node rightNode = _internal[nodeIndex + 2];

                    leftNode.Count = index;

                    node.Value = value;
                    node.Count = index + 1;

                    rightNode.Value = leftNode.Value;

                    _internal[nodeIndex] = leftNode;
                    _internal[nodeIndex + 1] = node;
                    _internal[nodeIndex + 2] = rightNode;
                }
                else if (!eqCurrentLeft && eqCurrentRight){
                    // [X,Y,Y] -> [X,A,Y]
                    _internal.InsertRange(nodeIndex, 1);

                    Node node = _internal[nodeIndex];
                    node.Value = value;
                    node.Count = hasLeft ? _internal[leftNodeIndex].Count + 1 : 1;
                    _internal[nodeIndex] = node;
                }
                else if (eqCurrentLeft){
                    // [X,X,Y] -> [X,A,Y]
                    _internal.InsertRange(nodeIndex, 1);

                    Node node = _internal[nodeIndex + 1];
                    Node leftNode = _internal[leftNodeIndex];

                    node.Value = value;
                    node.Count = leftNode.Count;

                    leftNode.Count--;

                    _internal[nodeIndex + 1] = node;
                    _internal[leftNodeIndex] = leftNode;
                }
                else{
                    // [X,Y,X] -> [X,A,X] or [X,Y,Z] -> [X,A,Z]
                    Node node = _internal[nodeIndex];
                    node.Value = value;
                    _internal[nodeIndex] = node;
                }
            }

            return true;
        }

        /// <summary>
        ///     The value at a decompressed position and the exclusive end of the run that holds it. Complexity: O(log n).
        /// </summary>
        public int RunEnd(int index, out T value){
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if ((uint)index >= (uint)Length)
                throw new IndexOutOfRangeException($"{index} is out of range for the given data of length {Length}");
#endif
            Node node = _internal[BinarySearch(index)];
            value = node.Value;
            return node.Count;
        }

        /// <summary>
        ///     Sets <paramref name="count" /> positions from <paramref name="start" /> to one value: the runs they cover
        ///     are replaced by one run, joined with equal neighbours. Complexity: O(log n) plus moving the nodes after
        ///     the range once.
        /// </summary>
        public void SetRange(int start, int count, T value){
            if (count <= 0) return;
            int end = start + count;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (start < 0 || end > Length)
                throw new IndexOutOfRangeException($"{start}..{end} is out of range for the given data of length {Length}");
#endif
            int first = BinarySearch(start), last = BinarySearch(end - 1);
            int firstStart = first > 0 ? _internal[first - 1].Count : 0;
            Node lastNode = _internal[last];

            // The new nodes in place of first..last: what is left of the first run, the range, what is left of the last
            Node a = default, b = default, c = default;
            int made = 0;
            if (start > firstStart) Put(ref a, ref b, ref c, ref made, new Node(_internal[first].Value, start));
            Put(ref a, ref b, ref c, ref made, new Node(value, end));
            if (end < lastNode.Count) Put(ref a, ref b, ref c, ref made, new Node(lastNode.Value, lastNode.Count));

            // Join the runs on either side when they hold the same value
            int from = first, to = last;
            if (from > 0 && _internal[from - 1].Value.Equals(a.Value)) from--;
            if (to < _internal.Length - 1 && _internal[to + 1].Value.Equals(Last(a, b, c, made).Value)){
                to++;
                SetLast(ref a, ref b, ref c, made, _internal[to].Count);
            }

            int old = to - from + 1;
            if (made < old) _internal.RemoveRange(from + made, old - made);
            else if (made > old) _internal.InsertRange(from + old, made - old);
            _internal[from] = a;
            if (made > 1) _internal[from + 1] = b;
            if (made > 2) _internal[from + 2] = c;
        }

        /// <summary>Appends a node to the up to three new nodes of <see cref="SetRange" />, joined with the one before when equal.</summary>
        private static void Put(ref Node a, ref Node b, ref Node c, ref int made, Node node){
            switch (made){
                case 0:
                    a = node;
                    made = 1;
                    return;
                case 1 when a.Value.Equals(node.Value):
                    a.Count = node.Count;
                    return;
                case 1:
                    b = node;
                    made = 2;
                    return;
                case 2 when b.Value.Equals(node.Value):
                    b.Count = node.Count;
                    return;
                default:
                    c = node;
                    made = 3;
                    return;
            }
        }

        private static Node Last(Node a, Node b, Node c, int made){
            return made == 1 ? a : made == 2 ? b : c;
        }

        private static void SetLast(ref Node a, ref Node b, ref Node c, int made, int end){
            if (made == 1) a.Count = end;
            else if (made == 2) b.Count = end;
            else c.Count = end;
        }

        /// <summary>
        ///     Returns the left neighbor value relative to the specified index.
        /// </summary>
        /// <param name="index">The decompressed index.</param>
        /// <param name="value">The value to receive the left neighbor.</param>
        /// <returns>True if a left neighbor exists.</returns>
        public bool TryLeftOf(int index, out T value){
            (bool has, T v, _) = LeftOf(index, NodeIndex(index));
            value = v;
            return has;
        }

        /// <summary>
        ///     Returns the right neighbor value relative to the specified index.
        /// </summary>
        /// <param name="index">The decompressed index.</param>
        /// <param name="value">The value to receive the right neighbor.</param>
        /// <returns>True if a right neighbor exists.</returns>
        public bool TryRightOf(int index, out T value){
            (bool has, T v, _) = RightOf(index, NodeIndex(index));
            value = v;
            return has;
        }

        private (bool hasValue, T value, int nodeIndex) LeftOf(int index, int nodeIndex){
            if (nodeIndex == 0)
                // First node
                return index == 0 ? (false, default, -1) : (true, _internal[nodeIndex].Value, nodeIndex);

            Node left = _internal[nodeIndex - 1];
            Node node = _internal[nodeIndex];

            return index - 1 < left.Count ? (true, left.Value, nodeIndex - 1) : (true, node.Value, nodeIndex);
        }

        private (bool hasValue, T value, int nodeIndex) RightOf(int index, int nodeIndex){
            if (nodeIndex == CompressedLength - 1)
                // Last node
                return index == Length - 1 ? (false, default, -1) : (true, _internal[nodeIndex].Value, nodeIndex);

            Node right = _internal[nodeIndex + 1];
            Node node = _internal[nodeIndex];

            return index + 1 >= node.Count ? (true, right.Value, nodeIndex + 1) : (true, node.Value, nodeIndex);
        }

        /// <summary>
        ///     Binary search for the node containing a decompressed index.
        /// </summary>
        /// <param name="index">The decompressed index to search for.</param>
        /// <returns>The internal node index containing the given index.</returns>
        private int BinarySearch(int index){
            int min = 0;
            int max = _internal.Length - 1;

            while (min <= max){
                int mid = (max + min) >> 1;
                int count = _internal[mid].Count;

                if (index == count) return mid + 1;

                if (index < count) max = mid - 1;
                else min = mid + 1;
            }

            return min;
        }

        /// <summary>
        ///     Human-readable representation for debugging (Editor).
        /// </summary>
        public override string ToString(){
            StringBuilder sb = new($"Length: {Length}, Compressed: {CompressedLength}\n");

            foreach (Node node in _internal) sb.AppendLine($"[Data: {node.Value}, Count: {node.Count}]");

            return sb.ToString();
        }

        /// <summary>
        ///     Clears all stored intervals and resets the decompressed length.
        /// </summary>
        public void Clear(){
            _internal.Clear();
            Length = 0;
        }

        /// <summary>
        ///     A compressed node by index (value and exclusive end of its run), for run-wise readers.
        /// </summary>
        internal Node NodeAt(int nodeIndex){
            return _internal[nodeIndex];
        }

        /// <summary>
        ///     Gets a read-only view of the internal compressed nodes.
        /// </summary>
        internal UnsafeList<Node>.ReadOnly Internal => _internal.AsReadOnly();
    }
}
