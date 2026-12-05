p='Director.cs'; s=open(p,encoding='utf-8').read()
def rep(o,n):
    global s
    assert o in s, o[:80]; s=s.replace(o,n)
rep('''    static readonly Vector3 ShepA = new(-15, 3260, PawnZ); // Shepard's mark for the first half''','''    static Vector3 ShepA = new(-15, 3260, PawnZ); // Shepard's mark for the first half (shifted onto clean floor at runtime)''')
rep('''        walk = WalkClip.Load(WalkAnimPackage);
        BuildLayout();
        Console.WriteLine''','''        walk = WalkClip.Load(WalkAnimPackage);
        geo = Geometry.Load(CabinPath, new Vector3(-180, 3250, 1000), 900);
        // Slide the whole layout east until every mark stands on the lower floor (901) with room around it.
        for (float dx = 0; dx <= 80; dx += 5)
        {
            ShepA = new Vector3(-15 + dx, 3260, PawnZ);
            BuildLayout();
            var marks = new[] { JamesStart, JamesA, ShepA, JamesW, ShepW, JamesB, ShepB };
            if (marks.All(m => geo.Floor(m + new Vector3(0, 0, 60)) is { } f && MathF.Abs(f - 901) < 3 && Clearance(m + new Vector3(0, 0, 10)) >= 30)) break;
        }
        Console.WriteLine''')
rep('''        geo = Geometry.Load(CabinPath, new Vector3(-180, 3250, 1000), 900);
        foreach (var (name, p)''','''        foreach (var (name, p)''')
rep('''        // Walk to the aquarium: dolly alongside them on the open side of the room, framing both.
        for (float t = s.Start; t <= s.End + 0.001f; t += Math.Max(0.45f, (s.End - s.Start) / 7))
        {
            Vector3 j = Eye(info.James.Visual(t), false), p = Eye(info.Shep.Visual(t), true);
            Vector3 mid = (j + p) / 2;
            Vector3 cam = mid + new Vector3(55, -190, -12);
            keys.Add(new CamKey(t, cam, mid + new Vector3(0, 0, -15)));
            valid &= Valid(cam, [j, p], info, t);
        }
        float d = Vector3.Distance(keys[0].Pos, keys[0].Target);
        return new SolvedCam(keys, FovFor(175, d), d, valid, false);''','''        // Walk to the aquarium: dolly alongside them on the open side of the room, framing both.
        var offsets = new List<Vector3>();
        foreach (float oy in new[] { -190f, -165f, -140f, -120f })
            foreach (float ox in new[] { 55f, 25f, 0f, 85f })
                foreach (float oz in new[] { -12f, 0f, 10f })
                    offsets.Add(new Vector3(ox, oy, oz));
        foreach (var off in offsets)
        {
            keys.Clear(); valid = true;
            for (float t = s.Start; t <= s.End + 0.001f; t += Math.Max(0.45f, (s.End - s.Start) / 7))
            {
                Vector3 j = Eye(info.James.Visual(t), false), p = Eye(info.Shep.Visual(t), true);
                Vector3 mid = (j + p) / 2;
                Vector3 cam = mid + off;
                keys.Add(new CamKey(t, cam, mid + new Vector3(0, 0, -15)));
                valid &= Valid(cam, [j, p], info, t);
            }
            if (valid) break;
        }
        float d = Vector3.Distance(keys[0].Pos, keys[0].Target);
        return new SolvedCam(keys, FovFor(175, d), d, valid, offsets.Count > 0 && keys[0].Pos != keys[0].Target);''')
open(p,'w',encoding='utf-8').write(s); print('ok')
