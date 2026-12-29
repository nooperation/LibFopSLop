using System.Numerics;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Avalonia.World
{
    public enum LineUpMode
    {
        LowSides,
        Centres,
        HighSides,

        /// <summary>The same gap between each two, with the first and the last where they are.</summary>
        EvenGaps,

        /// <summary>Each against the one before it, starting from the lowest.</summary>
        SideBySide,
    }

    /// <summary>Works out how far each selected object moves to line up with the others along one axis.</summary>
    public static class SelectionLineUp
    {
        /// <summary>The distance to move for each box, in the order given. <paramref name="axis"/> is 0 for X, 1 for Y, 2 for Z.</summary>
        public static float[] Distances(IReadOnlyList<UprightBox> boxes, int axis, LineUpMode mode)
        {
            var moves = new float[boxes.Count];
            if (boxes.Count < 2)
            {
                return moves;
            }

            var low = boxes.Min(box => box.Low[axis]);
            var high = boxes.Max(box => box.High[axis]);
            if (mode is LineUpMode.LowSides or LineUpMode.Centres or LineUpMode.HighSides)
            {
                for (var index = 0; index < moves.Length; index++)
                {
                    var box = boxes[index];
                    moves[index] = mode switch
                    {
                        LineUpMode.LowSides => low - box.Low[axis],
                        LineUpMode.HighSides => high - box.High[axis],
                        _ => (low + high - box.Low[axis] - box.High[axis]) / 2,
                    };
                }

                return moves;
            }

            var order = Enumerable.Range(0, boxes.Count).OrderBy(index => boxes[index].Low[axis] + boxes[index].High[axis]).ToArray();
            var gap = 0f;
            var at = low;
            if (mode == LineUpMode.EvenGaps)
            {
                // The objects at both ends stay; what is between them shares the room left over, which is less than none
                // when they overlap
                var first = boxes[order[0]];
                var last = boxes[order[^1]];
                gap = (last.High[axis] - first.Low[axis] - order.Sum(index => boxes[index].High[axis] - boxes[index].Low[axis])) / (order.Length - 1);
                at = first.Low[axis];
            }

            foreach (var index in order)
            {
                var box = boxes[index];
                moves[index] = at - box.Low[axis];
                at += box.High[axis] - box.Low[axis] + gap;
            }

            return moves;
        }

        /// <summary>The nearest grid point, halves upwards (LLToolsSnapObjectXY, llviewermenu.cpp:5951-5996). Height stays.</summary>
        public static Vector3 SnapToGrid(Vector3 position, float unit) => new(
            MathF.Floor(position.X / unit + 0.5f) * unit,
            MathF.Floor(position.Y / unit + 0.5f) * unit,
            position.Z);
    }
}
