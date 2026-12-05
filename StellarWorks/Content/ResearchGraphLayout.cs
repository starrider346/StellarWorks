using System.Numerics;
using StellarWorks.API;

namespace StellarWorks.Content
{
    internal sealed record ResearchGraphNode(ContentId Id, int CategoryOrder, IReadOnlyList<ContentId> Prerequisites);

    internal sealed record ResearchGraphRoute(ContentId From, ContentId To, IReadOnlyList<Vector2> Points);

    internal sealed class ResearchGraphLayout
    {
        internal const float NodeSize = 52;
        private const float Padding = 46;
        private const float NodeGap = 22;
        private const float LaneGap = 9;
        private const float PortGap = 20;
        private const float ColumnPitch = 166;

        private ResearchGraphLayout(Dictionary<ContentId, Vector2> positions, ResearchGraphRoute[] routes, Vector2 size)
        {
            Positions = positions;
            Routes = routes;
            Size = size;
        }

        internal IReadOnlyDictionary<ContentId, Vector2> Positions { get; }
        internal IReadOnlyList<ResearchGraphRoute> Routes { get; }
        internal Vector2 Size { get; }

        internal static ResearchGraphLayout Arrange(IEnumerable<ResearchGraphNode> definitions)
        {
            var nodes = definitions.OrderBy(node => node.CategoryOrder).ThenBy(node => node.Id).ToArray();
            if (nodes.Length == 0)
            {
                return new ResearchGraphLayout(new(), Array.Empty<ResearchGraphRoute>(), Vector2.Zero);
            }

            var vertices = nodes.ToDictionary(node => node.Id, _ => new Vertex(isNode: true));
            var edges = new List<Edge>();
            foreach (var node in nodes)
            {
                var child = vertices[node.Id];
                foreach (var id in node.Prerequisites.Distinct().OrderBy(id => id))
                {
                    if (!vertices.TryGetValue(id, out var parent))
                    {
                        continue;
                    }
                    parent.Children.Add(child);
                    child.Incoming++;
                    edges.Add(new Edge(id, node.Id, parent, child));
                }
            }

            AssignColumns(nodes.Select(node => vertices[node.Id]));
            var columns = Enumerable.Range(0, vertices.Values.Max(vertex => vertex.Column) + 1)
                .Select(_ => new Column()).ToArray();
            foreach (var node in nodes)
            {
                var vertex = vertices[node.Id];
                columns[vertex.Column].Vertices.Add(vertex);
            }

            foreach (var edge in edges)
            {
                var from = edge.Start;
                for (var index = from.Column + 1; index < edge.End.Column; index++)
                {
                    var slot = new Vertex(isNode: false) { Column = index };
                    columns[index].Vertices.Add(slot);
                    AddSegment(edge, from, slot);
                    from = slot;
                }
                AddSegment(edge, from, edge.End);
            }

            OrderRows(columns);
            var height = columns.Max(column => column.Vertices.Sum(vertex => vertex.Height));
            foreach (var column in columns)
            {
                var y = Padding + (height - column.Vertices.Sum(vertex => vertex.Height)) / 2;
                foreach (var vertex in column.Vertices)
                {
                    vertex.Y = y + vertex.Height / 2;
                    y += vertex.Height;
                }
            }

            columns[0].X = Padding + NodeSize / 2;
            for (var index = 0; index < columns.Length - 1; index++)
            {
                var column = columns[index];
                var lanes = AssignLanes(column);
                columns[index + 1].X = column.X + Math.Max(ColumnPitch, NodeSize + 2 * PortGap + lanes * LaneGap);
            }

            var positions = vertices.ToDictionary(pair => pair.Key,
                pair => new Vector2(columns[pair.Value.Column].X, pair.Value.Y));
            var size = new Vector2(columns[columns.Length - 1].X + NodeSize / 2 + Padding, height + 2 * Padding);
            return new ResearchGraphLayout(positions, edges.Select(edge => MakeRoute(edge, columns)).ToArray(), size);
        }

        private static void AssignColumns(IEnumerable<Vertex> vertices)
        {
            var all = vertices.ToArray();
            var ready = new Queue<Vertex>(all.Where(vertex => vertex.Incoming == 0));
            var visited = 0;
            while (ready.Count != 0)
            {
                var parent = ready.Dequeue();
                visited++;
                foreach (var child in parent.Children)
                {
                    child.Column = Math.Max(child.Column, parent.Column + 1);
                    if (--child.Incoming == 0)
                    {
                        ready.Enqueue(child);
                    }
                }
            }
            if (visited != all.Length)
            {
                throw new InvalidDataException("The displayed research graph contains a prerequisite cycle.");
            }
        }

        private static void AddSegment(Edge edge, Vertex from, Vertex to)
        {
            var segment = new Segment(from, to);
            edge.Segments.Add(segment);
            from.Outgoing.Add(segment);
            to.Previous.Add(from);
        }

        private static void OrderRows(Column[] columns)
        {
            foreach (var column in columns)
            {
                SetRanks(column);
            }

            for (var pass = 0; pass < 2; pass++)
            {
                for (var index = 1; index < columns.Length; index++)
                {
                    Reorder(columns[index], vertex => vertex.Previous.Count == 0
                        ? vertex.Rank : vertex.Previous.Average(parent => parent.Rank));
                }
                for (var index = columns.Length - 2; index >= 0; index--)
                {
                    Reorder(columns[index], vertex => vertex.Outgoing.Count == 0
                        ? vertex.Rank : vertex.Outgoing.Average(segment => segment.To.Rank));
                }
            }

            static void Reorder(Column column, Func<Vertex, double> score)
            {
                column.Vertices = column.Vertices.OrderBy(score).ToList();
                SetRanks(column);
            }

            static void SetRanks(Column column)
            {
                for (var index = 0; index < column.Vertices.Count; index++)
                {
                    column.Vertices[index].Rank = (index + .5) / column.Vertices.Count;
                }
            }
        }

        private static int AssignLanes(Column column)
        {
            var branches = column.Vertices.Where(vertex => vertex.Outgoing.Count != 0)
                .Select(vertex => (Vertex: vertex,
                    Top: Math.Min(vertex.Y, vertex.Outgoing.Min(segment => segment.To.Y)),
                    Bottom: Math.Max(vertex.Y, vertex.Outgoing.Max(segment => segment.To.Y))))
                .Where(branch => branch.Bottom > branch.Top).OrderBy(branch => branch.Top);
            var laneEnds = new List<float>();
            foreach (var branch in branches)
            {
                var lane = laneEnds.FindIndex(end => end + LaneGap < branch.Top);
                if (lane == -1)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(branch.Bottom);
                }
                else
                {
                    laneEnds[lane] = branch.Bottom;
                }
                branch.Vertex.Lane = lane;
            }
            return laneEnds.Count;
        }

        private static ResearchGraphRoute MakeRoute(Edge edge, Column[] columns)
        {
            var points = new List<Vector2> { new(columns[edge.Start.Column].X + NodeSize / 2, edge.Start.Y) };
            foreach (var segment in edge.Segments)
            {
                var from = segment.From;
                var to = segment.To;
                if (from.Y != to.Y)
                {
                    var bend = columns[from.Column].X + NodeSize / 2 + PortGap + from.Lane * LaneGap;
                    points.Add(new Vector2(bend, from.Y));
                    points.Add(new Vector2(bend, to.Y));
                }
                var end = columns[to.Column].X - (to.IsNode ? NodeSize / 2 : 0);
                points.Add(new Vector2(end, to.Y));
            }
            return new ResearchGraphRoute(edge.From, edge.To, points);
        }

        private sealed class Vertex
        {
            internal Vertex(bool isNode) => IsNode = isNode;
            internal bool IsNode { get; }
            internal float Height => IsNode ? NodeSize + NodeGap : 2 * LaneGap;
            internal List<Vertex> Children { get; } = new();
            internal List<Vertex> Previous { get; } = new();
            internal List<Segment> Outgoing { get; } = new();
            internal int Incoming;
            internal int Column;
            internal int Lane;
            internal double Rank;
            internal float Y;
        }

        private sealed class Column
        {
            internal List<Vertex> Vertices = new();
            internal float X;
        }

        private sealed record Segment(Vertex From, Vertex To);

        private sealed record Edge(ContentId From, ContentId To, Vertex Start, Vertex End)
        {
            internal List<Segment> Segments { get; } = new();
        }
    }
}
