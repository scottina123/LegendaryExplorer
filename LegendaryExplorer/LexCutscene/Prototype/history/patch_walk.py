p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(old, new):
    global s
    if old not in s:
        raise SystemExit('missing: ' + old[:80])
    s = s.replace(old, new)

rep('''    static readonly Vector3 PlayerPos = new(-60, 3330, 990);
    static readonly Vector3 JamesPos = new(-150, 3400, 990);
    const float PlayerEye = 72, JamesEye = 80;
    static Vector3 U => Vector3.Normalize(Flat(JamesPos - PlayerPos));            // Player -> James
    static Vector3 Side => new(-U.Y < 0 ? -U.Y : U.Y, -U.Y < 0 ? U.X : -U.X, 0);   // fixed camera side (toward -Y)
    static Vector3 Mid => (PlayerPos + JamesPos) / 2;

    enum Setup { Two, Ots, OtsTight, SingleMcu, SingleCu, SingleEcu, Kiss }''', '''    const float PlayerEye = 72, JamesEye = 80;

    /// <summary>Where both actors stand, plus the side of their eyeline the cameras stay on (180-degree rule).</summary>
    sealed record Blocking(Vector3 P, Vector3 J, Vector3 SideHint)
    {
        public Vector3 U => Vector3.Normalize(Flat(J - P));
        public Vector3 Mid => (P + J) / 2;
        public Vector3 Side
        {
            get { var a = new Vector3(-U.Y, U.X, 0); return Vector3.Dot(a, SideHint) >= 0 ? a : -a; }
        }
    }

    // A: near the stage marks E0/R0 leave them on. B: after James walks toward the side of the cabin BioWare's own
    // James scene uses; floor positions from BioWare cabin scenes.
    static readonly Blocking BlockA = new(new Vector3(-60, 3330, 990), new Vector3(-150, 3400, 990), new Vector3(0, -1, 0));
    static readonly Blocking BlockB = new(new Vector3(-75, 3250, 990), new Vector3(-160, 3190, 990), new Vector3(1, 0, 0));
    const string WalkLine = "I've been thinking about after all this.";

    enum Setup { Two, Ots, OtsTight, SingleMcu, SingleCu, SingleEcu, Kiss, Walk }''')

rep('''        public string Direction; public bool PlayerSpeaks; public float Length; public float VoStart; public int Depth; public string Pred;''',
'''        public string Direction; public bool PlayerSpeaks; public float Length; public float VoStart; public int Depth; public string Pred;
        public Blocking Block; public bool Walk;''')

rep('''        // ---------- Plan ----------''', '''        var walkNode = order.FirstOrDefault(o => o.Text.Trim() == WalkLine);
        int walkDepth = walkNode?.Depth ?? int.MaxValue;
        foreach (var info in order)
        {
            info.Walk = info == walkNode;
            info.Block = info.Depth > walkDepth ? BlockB : BlockA;
        }

        // ---------- Plan ----------''')

rep('''        if (first)
        {''', '''        if (info.Walk)
        {
            info.Shots.Add(new Shot(0, Math.Min(3.3f, d * 0.55f), Setup.Walk, false, true));
            info.Shots.Add(new Shot(Math.Min(3.3f, d * 0.55f), d, Setup.OtsTight, false, true));
            return;
        }
        if (first)
        {''')

rep('''            bool kissNode = info.Shots.Any(s => s.Setup == Setup.Kiss);
            Vector3 p = kissNode ? Mid - U * 50 : PlayerPos;
            Vector3 j = kissNode ? Mid + U * 50 : JamesPos;
            float pYaw = Yaw(j - p), jYaw = Yaw(p - j);
            var newGroups = new List<ExportEntry> { convGroup };
            var playerTracks = new List<ExportEntry> { MakeMove(tMove, interp, [(0f, p, new Vector3(0, 0, pYaw))], "CIM_Constant") };
            var ownerTracks = new List<ExportEntry> { MakeMove(tMove, interp, [(0f, j, new Vector3(0, 0, jYaw))], "CIM_Constant") };
            var (pg, og) = Gestures(info);''', '''            bool kissNode = info.Shots.Any(s => s.Setup == Setup.Kiss);
            var block = info.Block;
            Vector3 p = kissNode ? block.Mid - block.U * 50 : block.P;
            Vector3 j = kissNode ? block.Mid + block.U * 50 : block.J;
            float pYaw = Yaw(j - p), jYaw = Yaw(p - j);
            var newGroups = new List<ExportEntry> { convGroup };
            ExportEntry playerMove, ownerMove;
            var (pg, og) = Gestures(info);
            if (info.Walk)
            {
                // James walks from mark A to mark B while talking; Shepard follows a beat later.
                var a = BlockA; var b = BlockB;
                float jWalk = Yaw(b.J - a.J), pWalk = Yaw(b.P - a.P);
                ownerMove = MakeMove(tMove, interp, [
                    (0f, a.J, new Vector3(0, 0, Yaw(a.P - a.J))), (0.5f, a.J, new Vector3(0, 0, jWalk)),
                    (2.3f, b.J, new Vector3(0, 0, jWalk)), (2.8f, b.J, new Vector3(0, 0, Yaw(b.P - b.J)))], "CIM_Linear");
                playerMove = MakeMove(tMove, interp, [
                    (0f, a.P, new Vector3(0, 0, Yaw(a.J - a.P))), (1.6f, a.P, new Vector3(0, 0, pWalk)),
                    (3.2f, b.P, new Vector3(0, 0, pWalk)), (3.6f, b.P, new Vector3(0, 0, Yaw(b.J - b.P)))], "CIM_Linear");
                og = [new G(0.45f, "HMM_DP_WanderSouth", "DL_WanderSouth", 1f), new G(2.35f, "POSE", "DL_Idle", 1f), new G(3.7f, "HMM_DL_HeadGesture", "DL_Head_05", 0.85f)];
                pg = [new G(1.55f, "HMM_DP_WanderSouth", "DL_WanderSouth", 1f), new G(3.25f, "POSE", "DL_Idle", 1f), new G(4.6f, "HMM_DL_StandingDefault", "DL_HeadNod", 0.8f)];
            }
            else
            {
                playerMove = MakeMove(tMove, interp, [(0f, p, new Vector3(0, 0, pYaw))], "CIM_Constant");
                ownerMove = MakeMove(tMove, interp, [(0f, j, new Vector3(0, 0, jYaw))], "CIM_Constant");
            }
            var playerTracks = new List<ExportEntry> { playerMove };
            var ownerTracks = new List<ExportEntry> { ownerMove };''')

rep('''                var (start, end, fov, dist) = CameraFor(s, p, j);''', '''                var (start, end, fov, dist) = info.Walk && s.Setup == Setup.Walk
                    ? WalkCamera()
                    : CameraFor(s, info.Walk ? BlockB.P : p, info.Walk ? BlockB.J : j, info.Walk ? BlockB.Side : block.Side);''')

rep('''    static (Cam Start, Cam End, float Fov, float Dist) CameraFor(Shot s, Vector3 p, Vector3 j)
    {''', '''    /// <summary>Wide side angle that pans with James from mark A to mark B.</summary>
    static (Cam Start, Cam End, float Fov, float Dist) WalkCamera()
    {
        Vector3 eye = new(0, 0, JamesEye);
        Vector3 center = (BlockA.J + BlockB.J + BlockA.P + BlockB.P) / 4;
        Vector3 pos = center + new Vector3(230, 10, 0) + new Vector3(0, 0, JamesEye - 8);
        Vector3 startTarget = BlockA.J + eye + new Vector3(0, 0, -15);
        Vector3 endTarget = (BlockB.J + BlockB.P) / 2 + eye + new Vector3(0, 0, -15);
        float distance = Vector3.Distance(pos, endTarget);
        float vfov = 2 * MathF.Atan(230 / (2 * distance));
        float hfov = Math.Clamp(2 * MathF.Atan(MathF.Tan(vfov / 2) * 16f / 9f) * 180f / MathF.PI, 20, 70);
        Vector3 endPos = pos + new Vector3(-8, -10, 0);
        return (new Cam(pos, LookRot(pos, startTarget)), new Cam(endPos, LookRot(endPos, endTarget)), hfov, distance);
    }

    static (Cam Start, Cam End, float Fov, float Dist) CameraFor(Shot s, Vector3 p, Vector3 j, Vector3 side)
    {''')

rep('''        Vector3 toOther = Vector3.Normalize(Flat(other - subj));
        Vector3 side = Side;''', '''        Vector3 toOther = Vector3.Normalize(Flat(other - subj));''')

rep('''            sp.AddOrReplaceProp(new NameProperty("None", "nmPoseSet"));
            sp.AddOrReplaceProp(new NameProperty("None", "nmPoseAnim"));
            sp.AddOrReplaceProp(new NameProperty(g.Set, "nmGestureSet"));
            sp.AddOrReplaceProp(new NameProperty(g.Anim, "nmGestureAnim"));''', '''            bool pose = g.Set == "POSE";
            sp.AddOrReplaceProp(new NameProperty(pose ? "HMM_DL_StandingDefault" : "None", "nmPoseSet"));
            sp.AddOrReplaceProp(new NameProperty(pose ? g.Anim : "None", "nmPoseAnim"));
            sp.AddOrReplaceProp(new NameProperty(pose ? "None" : g.Set, "nmGestureSet"));
            sp.AddOrReplaceProp(new NameProperty(pose ? "None" : g.Anim, "nmGestureAnim"));''')

rep('''            sp.AddOrReplaceProp(new BoolProperty(true, "bOneShotAnim"));''', '''            sp.AddOrReplaceProp(new BoolProperty(!pose, "bOneShotAnim"));''')

open(p, 'w', encoding='utf-8').write(s)
print('patched')
