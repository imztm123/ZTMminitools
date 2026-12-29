using System;
using System.Collections.Generic;
using System.Numerics;
using Circle = DeepDungeon.Fsd.Dalamud.Runtime.Floor.ZaghnalEscape.Circle;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// Only used if no straight line reaches safety. Grid edges are checked against
// walls and every active blast. Project only the next visible leg to live ground.
internal static class BlastEscapeRoute
{
	private const float Step = 1.5f;
	private const int MaxVisits = 512;

	private static bool Allowed(ReadOnlySpan<Circle> circles, Vector3 start, Vector3 a, Vector3 b)
	{
		Vector2 from = new(a.X, a.Z), delta = new(b.X-a.X, b.Z-a.Z);
		foreach (var c in circles)
		{
			float initial = c.Clearance(start);
			// A bend may take us a little nearer to the current cast. Never
			// cross a second blast or re-enter one we already escaped.
			float min = initial >= 0 ? c.Radius + Math.Min(initial, ZaghnalEscape.Margin)
				: c.Clearance(a) >= 0 ? c.Radius : Math.Max(0, c.Radius + initial - 3f);
			var offset = new Vector2(c.Center.X, c.Center.Z) - from;
			float t = Math.Clamp(Vector2.Dot(offset, delta) / Math.Max(0.001f, delta.LengthSquared()), 0, 1);
			if ((offset - delta * t).LengthSquared() + 0.001f < min * min) return false;
		}
		return true;
	}

	internal static Vector3? Next(ReadOnlySpan<Circle> circles, Vector3 start,
		Func<Vector3,Vector3,bool> traverse, Func<Vector3,Vector3?> project)
	{
		float before = ZaghnalEscape.Clearance(circles, start);
		if (before >= ZaghnalEscape.Margin) return null;
		const float goal = ZaghnalEscape.Margin + 0.6f;
		var queue = new PriorityQueue<(int X,int Z),float>();
		var nodes = new Dictionary<(int X,int Z),((int X,int Z) Parent,float Cost)>();
		var visited = new HashSet<(int X,int Z)>();
		Vector3 Position((int X,int Z) key) => start + new Vector3(key.X * Step,0,key.Z * Step);
		nodes[default] = (default,0);
		queue.Enqueue(default,0);
		(int X,int Z) exit = default;
		float best = Math.Max(before, 0.6f);
		while (visited.Count < MaxVisits && queue.TryDequeue(out var key,out _))
		{
			if (!visited.Add(key)) continue;
			var a = Position(key);
			float clearance = ZaghnalEscape.Clearance(circles, a);
			if (clearance > best) { best = clearance; exit = key; }
			if (clearance >= goal) break;
			for (int x=-1; x<=1; x++)
			for (int z=-1; z<=1; z++)
			{
				var next = (key.X+x, key.Z+z);
				if (visited.Contains(next)) continue;
				float cost = nodes[key].Cost + Step * (x*z == 0 ? 1f : 1.414214f);
				if (nodes.TryGetValue(next, out var old) && old.Cost <= cost) continue;
				var dest = Position(next);
				if (!Allowed(circles,start,a,dest) || !traverse(a,dest)) continue;
				nodes[next] = (key,cost);
				queue.Enqueue(next, cost + Math.Max(0,goal-ZaghnalEscape.Clearance(circles,dest)));
			}
		}
		while (exit != (0,0))
		{
			var leg = Position(exit);
			if (Allowed(circles,start,start,leg) && traverse(start,leg) && project(leg) is { } point
				&& traverse(start,point) && Allowed(circles,start,start,point)) return point;
			exit = nodes[exit].Parent;
		}
		return null;
	}
}
