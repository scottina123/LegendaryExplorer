p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(o, n):
    global s
    if o not in s:
        raise SystemExit('missing: ' + o[:90])
    s = s.replace(o, n)

# B marks = the hack's E65 placement, exactly.
rep('''        ShepB = HackSpot - new Vector3(0, Intimate / 2, 0);
        JamesB = HackSpot + new Vector3(0, Intimate / 2, 0);''',
'''        // The hack's E65 placement after its aquarium move (kept exactly as the hack had it).
        ShepB = new Vector3(-189, 3266, 991);
        JamesB = new Vector3(-195, 3320, 991);''')

# Keep the hack's R55 (the move) and E65 (placement) untouched; direct everything else.
rep('''        int maxDepth = Math.Max(1, order.Max(o => o.Depth));

        // ---------- Blocking per node ----------''',
'''        int maxDepth = Math.Max(1, order.Max(o => o.Depth));
        var keepOriginal = directed.Where(o => o == walkNode || o.Text.Trim() == "And now?").ToList();
        Console.WriteLine("kept exactly as the hack: " + string.Join(", ", keepOriginal.Select(o => $"{o.Id} \\"{o.Text}\\"")));
        directed = directed.Except(keepOriginal).ToList();

        // ---------- Blocking per node ----------''')
rep('''            info.Walk = info == walkNode;''', '''            info.Walk = false; // the aquarium move is the hack's own R55, kept verbatim''')

# Stage-mark facing in every node (re-asserted at t=0), James on arrival in the approach.
rep('''            if (info.Kiss) { james.Add(0, HackKissJames, 270); shep.Add(0, HackKissShep, 90); } // hack's exact kiss placement
            else { james.Add(0, JamesB, 270); shep.Add(0, ShepB, 90); }''',
'''            if (info.Kiss) { james.Add(0, HackKissJames, 270); shep.Add(0, HackKissShep, 90); } // hack's exact kiss placement
            else
            {
                james.Add(0, JamesB, 270); shep.Add(0, ShepB, 90);
                james.Facing.Add((0, "node7", 270)); shep.Facing.Add((0, "Node3", 90));
            }''')
rep('''            james.Add(0, JamesA, 0); shep.Add(0, ShepA, 180);
            info.CameraSide = new Vector3(0, -1, 0);
        }
        info.Shep = shep; info.James = james;''',
'''            james.Add(0, JamesA, 0); shep.Add(0, ShepA, 180);
            james.Facing.Add((0, "node5", 0)); shep.Facing.Add((0, "node6", 180));
            info.CameraSide = new Vector3(0, -1, 0);
        }
        info.Shep = shep; info.James = james;''')

# SetFacing tracks live in the Conversation group, like BioWare's (E0/R0).
rep('''            if (info.Shep.Facing.Count > 0) playerTracks.Add(MakeFacing(tFacing, interp, "Player", info.Shep.Facing));
            if (info.James.Facing.Count > 0) ownerTracks.Add(MakeFacing(tFacing, interp, "hench_marine", info.James.Facing));''',
'''            var facingTracks = new List<ExportEntry>();
            if (info.Shep.Facing.Count > 0) facingTracks.Add(MakeFacing(tFacing, interp, "Player", info.Shep.Facing));
            if (info.James.Facing.Count > 0) facingTracks.Add(MakeFacing(tFacing, interp, "hench_marine", info.James.Facing));
            foreach (var ft in facingTracks) ft.Parent = convGroup;
            SetTracks(convGroup, convKeep.Concat(facingTracks).ToList());''')
open(p, 'w', encoding='utf-8').write(s)
print('patched v7')
