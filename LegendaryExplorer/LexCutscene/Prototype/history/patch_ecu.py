p='Director.cs'; s=open(p,encoding='utf-8').read()
old1='''            _ => emotional ? Setup.SingleEcu : Setup.SingleCu
        };'''
new1='''            _ => ecuOk ? Setup.SingleEcu : Setup.SingleCu
        };'''
old2='''        bool sp = info.PlayerSpeaks;'''
new2='''        bool sp = info.PlayerSpeaks;
        // Extreme close-ups only for real emotional peaks late in the scene, never twice in a row.
        bool ecuOk = emotional && !light && progress >= 0.75f && !(prev != null && prev.Setup == Setup.SingleEcu);'''
old3='''Setup.OtsTight or Setup.SingleMcu => Setup.SingleCu, _ => Setup.SingleEcu };'''
new3='''Setup.OtsTight or Setup.SingleMcu => Setup.SingleCu, _ => ecuOk ? Setup.SingleEcu : Setup.SingleCu };'''
for o,n in [(old1,new1),(old2,new2),(old3,new3)]:
    assert o in s, o; s=s.replace(o,n)
open(p,'w',encoding='utf-8').write(s); print('ok')
