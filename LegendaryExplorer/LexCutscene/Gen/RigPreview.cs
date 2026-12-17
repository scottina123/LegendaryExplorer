using System.Numerics;
using LexCutscene.Util;

namespace LexCutscene.Gen;

static class RigPreview
{
    public static string Write(Plan plan, Rig rig, NodePlan n, List<Skin> skins, int fps, string output, bool geometry)
    {
        if (n.Shots.Count == 0 || n.Length <= 0) throw new UsageException("A preview requires a shot with duration");
        var actors = n.Gestures.Keys.Where(n.ActorKeys.ContainsKey).ToArray();
        skins.RemoveAll(m => !actors.Contains(m.Actor));
        var frames = new List<object>();
        int count = (int)Math.Ceiling(n.Length * fps);
        for (int i = 0; i <= count; i++)
        {
            float t = Math.Min(n.Length, i / (float)fps);
            var bodies = actors.ToDictionary(a => a, a => rig.At(n, a, t));
            var s = n.Shots.LastOrDefault(x => x.Start <= t) ?? n.Shots[0];
            var cam = Scene.CamAt(s, t);
            var focus = Audit.Focus(n, t);
            var contacts = plan.Spec.Directions.GetValueOrDefault(n.Id)?.Contacts ?? [];
            var lines = Audit.Near(bodies).Select(h => new { a = MathX.A(h.From), b = MathX.A(h.To), label = h.Label, cm = h.Distance }).ToList();
            foreach (var c in contacts.Where(c => c.Start <= t && c.End >= t))
            {
                var p = bodies[rig.Tag(c.Actor)][c.Bone].P;
                var error = MotionEdits.Error(plan, rig, c, bodies);
                lines.Add(new { a = MathX.A(p), b = MathX.A(p + error), label = c.Bone + " residual", cm = error.Length() });
            }
            frames.Add(new
            {
                t,
                shot = n.Shots.IndexOf(s) + 1,
                pos = MathX.A(cam.Pos),
                cam.Pitch,
                cam.Yaw,
                cam.Fov,
                focus,
                joints = bodies.Values.Select(b => b.World.Where(p => rig.Parents.ContainsKey(p.Key) || p.Key is "God" or "Lips" or "Nose" or "Eyes")
                    .ToDictionary(p => p.Key, p => MathX.A(p.Value.P))),
                palettes = skins.Select(m => m.Palette(bodies[m.Actor])).ToArray(),
                lines
            });
        }
        var stage = geometry ? Scene.Load(plan).Geo?.Tris.SelectMany(tri => new[] { tri.A, tri.B, tri.C }).SelectMany(v => MathX.A(v)).ToArray() : null;
        var data = new { actors, n.Id, n.Text, frames, fps, skins, stage, parents = rig.Parents, rig.Warnings };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
        File.WriteAllText(output, Page.Replace("/*DATA*/", Json.Write(data, false).Replace("<", "\\u003c")));
        return Json.Write(new { output, n.Id, frames = frames.Count, meshes = skins.Count, rig.Warnings });
    }

    const string Page = """
<!doctype html><meta charset="utf-8"><title>LexCutscene · Performance review</title>
<style>
*{box-sizing:border-box}body{background:#10151b;color:#e2e9f2;font:15px system-ui;max-width:1320px;padding:16px;margin:auto}header,nav{display:flex;align-items:center;gap:15px;flex-wrap:wrap}h2{font-size:18px}small,footer{color:#a6b7c8}section{position:relative;aspect-ratio:16/9;background:radial-gradient(ellipse at 50% 35%,#344655,#131c26);border-radius:9px;overflow:hidden}canvas{position:absolute;width:100%;height:100%;touch-action:none}button{border:1px solid #4c6074;background:#243545;color:white;font:inherit;padding:6px 13px;border-radius:6px;cursor:pointer}input{accent-color:#65cad6}input[type=range]{width:100%;margin:12px 0}output{font:14px monospace;color:#8ee1e8}#note{color:#ffb992}#text{flex:1}footer{font-size:13px;margin-top:14px}
</style>
<header><h2 id="name"></h2><span id="text"></span><small id="cast"></small></header>
<section><canvas id="surface" width="1440" height="810"></canvas><canvas id="overlay" width="1440" height="810"></canvas></section>
<input id="time" type="range" min="0" value="0" aria-label="Frame">
<nav><button id="prev">−1</button><button id="play">Play</button><button id="next">+1</button><output id="clock"></output>
<button id="reset">Shot camera</button><label><input id="bones" type="checkbox"> Skeleton</label><label><input id="contact" type="checkbox" checked> Contacts</label><label><input id="focus" type="checkbox" checked> Focus</label><label id="stageOption"><input id="room" type="checkbox" checked> Level</label></nav>
<p id="note"></p><footer>Drag to orbit · Shift-drag to pan · Scroll to zoom · Space to play · Arrow keys to step. Joint and focus estimates exclude engine LookAt, facial dialogue and cloth simulation.</footer>
<script>
const d=/*DATA*/, $=s=>document.getElementById(s),slider=$('time'),c=$('overlay'),ctx=c.getContext('2d'), gl=$('surface').getContext('webgl2',{antialias:true});
$('name').textContent='Performance  /  '+d.id;$('text').textContent=d.text||'';$('cast').textContent=d.actors.join('  ·  ');slider.max=d.frames.length-1;
const rad=Math.PI/180,add=(a,b)=>a.map((v,i)=>v+b[i]),sub=(a,b)=>a.map((v,i)=>v-b[i]),mul=(a,s)=>a.map(v=>v*s),dot=(a,b)=>a.reduce((x,v,i)=>x+v*b[i],0),len=a=>Math.hypot(...a);
let orbit=null,play=false,last=0,pr,quad,fb,stage;
$('stageOption').hidden=!d.stage?.length;
function program(v,f){
 const p=gl.createProgram();
 for(const [kind,src] of [[gl.VERTEX_SHADER,v],[gl.FRAGMENT_SHADER,f]]){
  const s=gl.createShader(kind);gl.shaderSource(s,'#version 300 es\nprecision highp float;\n'+src);gl.compileShader(s);
  if(!gl.getShaderParameter(s,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(s));gl.attachShader(p,s)
 }
 gl.linkProgram(p);if(!gl.getProgramParameter(p,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(p));return p
}
const U=(p,s)=>gl.getUniformLocation(p,s);
if(gl&&(d.skins.length||d.stage?.length)){
 if(d.stage?.length){stage=gl.createBuffer();gl.bindBuffer(gl.ARRAY_BUFFER,stage);gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(d.stage),gl.STATIC_DRAW)}
 pr=program('layout(location=0) in vec3 xyz; uniform vec3 eye,r,u,f; uniform float lens; out vec3 pt; void main(){pt=xyz-eye;float z=dot(f,pt);gl_Position=vec4(dot(pt,r)*lens,dot(pt,u)*lens*1.777778,z-2.,z);}',
 'in vec3 pt; uniform vec3 tint,dof,r,u,f; out vec4 color; void main(){vec3 n=normalize(cross(dFdx(pt),dFdy(pt))); if(dot(n,pt)>0.)n=-n;float key=.30+.66*max(0.,dot(n,normalize(.92*u-.44*r-.86*f)));float rim=pow(max(0.,1.-abs(dot(n,normalize(pt)))),3.);float blur=clamp((abs(length(pt)-dof.x)-dof.y)*dof.z/90.,0.,1.);color=vec4(tint*key+vec3(.19,.22,.27)*rim,.1+.9*blur);}');
 quad=program('out vec2 uv;void main(){uv=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(uv*2.-1.,0.,1.);}',
 'in vec2 uv;uniform sampler2D image;out vec4 col;void main(){vec4 v=texture(image,uv);if(v.a<.01)discard;vec3 rgb=v.rgb;float w=1.;if(v.a>.105)for(int i=0;i<24;i++){float a=float(i)*2.4;vec2 p=uv+vec2(cos(a),sin(a))*sqrt(float(i))*1.8*(v.a-.1)/vec2(1440.,810.);vec4 s=texture(image,p);if(s.a>.01){rgb+=s.rgb;w++;}}col=vec4(rgb/w,1.);}');
 fb=gl.createFramebuffer();gl.bindFramebuffer(gl.FRAMEBUFFER,fb);
 gl.bindTexture(gl.TEXTURE_2D,gl.createTexture());gl.texStorage2D(gl.TEXTURE_2D,1,gl.RGBA8,1440,810);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR);
 gl.framebufferTexture2D(gl.FRAMEBUFFER,gl.COLOR_ATTACHMENT0,gl.TEXTURE_2D,gl.getParameter(gl.TEXTURE_BINDING_2D),0);
 const depth=gl.createRenderbuffer();gl.bindRenderbuffer(gl.RENDERBUFFER,depth);gl.renderbufferStorage(gl.RENDERBUFFER,gl.DEPTH_COMPONENT16,1440,810);gl.framebufferRenderbuffer(gl.FRAMEBUFFER,gl.DEPTH_ATTACHMENT,gl.RENDERBUFFER,depth);
 for(const m of d.skins){
  m.buf=gl.createBuffer();m.out=new Float32Array(m.positions.length);m.ib=gl.createBuffer();gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,m.ib);gl.bufferData(gl.ELEMENT_ARRAY_BUFFER,new Uint32Array(m.indices),gl.STATIC_DRAW)
 }
}else $('bones').checked=true;
function render(){
 const h=d.frames[+slider.value],a=(orbit?.yaw??h.yaw)*rad,b=(orbit?.pitch??h.pitch)*rad,
 f=[Math.cos(b)*Math.cos(a),Math.cos(b)*Math.sin(a),Math.sin(b)],r=[-Math.sin(a),Math.cos(a),0],u=[-Math.sin(b)*Math.cos(a),-Math.sin(b)*Math.sin(a),Math.cos(b)],
 eye=orbit?sub(orbit.at,mul(f,orbit.distance)):h.pos,lens=1/Math.tan((orbit?42:h.fov)*rad/2);
 const project=p=>{if(!p)return;let v=sub(p,eye),z=dot(v,f);if(z>1)return [720+720*lens*dot(v,r)/z,405-720*lens*dot(v,u)/z]};
 if(pr){
  gl.bindFramebuffer(gl.FRAMEBUFFER,fb);gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);gl.enable(gl.DEPTH_TEST);gl.useProgram(pr);
  for(let [k,v] of Object.entries({eye,r,u,f,dof:[h.focus.focus,h.focus.inner,$('focus').checked&&!orbit?h.focus.blur:0]}))gl.uniform3fv(U(pr,k),v);
  gl.uniform1f(U(pr,'lens'),lens);
  if(stage&&$('room').checked){
   gl.uniform3fv(U(pr,'tint'),[.31,.38,.46]);gl.bindBuffer(gl.ARRAY_BUFFER,stage);gl.enableVertexAttribArray(0);gl.vertexAttribPointer(0,3,gl.FLOAT,false,0,0);gl.drawArrays(gl.TRIANGLES,0,d.stage.length/3)
  }
  d.skins.forEach((m,k)=>{
   const p=m.positions,q=m.out,B=h.palettes[k];
   for(let i=0,j=0;i<p.length;i+=3,j+=4){
    q[i]=q[i+1]=q[i+2]=0;
    for(let l=j;l<j+4;l++){
     let w=m.weights[l]/255;if(!w)continue;let ix=m.bones[l]*12;
     for(let n=i;n<i+3;n++,ix+=4)q[n]+=w*(B[ix]*p[i]+B[ix+1]*p[i+1]+B[ix+2]*p[i+2]+B[ix+3])
    }
   }
   gl.uniform3fv(U(pr,'tint'),m.actor===d.actors[0]?[.58,.81,.92]:[.99,.76,.59]);
   gl.bindBuffer(gl.ARRAY_BUFFER,m.buf);gl.bufferData(gl.ARRAY_BUFFER,q,gl.DYNAMIC_DRAW);gl.enableVertexAttribArray(0);gl.vertexAttribPointer(0,3,gl.FLOAT,false,0,0);
   gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,m.ib);gl.drawElements(gl.TRIANGLES,m.indices.length,gl.UNSIGNED_INT,0)
  });
  gl.bindFramebuffer(gl.FRAMEBUFFER,null);gl.disable(gl.DEPTH_TEST);gl.clear(gl.COLOR_BUFFER_BIT);gl.useProgram(quad);gl.disableVertexAttribArray(0);gl.drawArrays(gl.TRIANGLES,0,3);
 }
 ctx.clearRect(0,0,1440,810);
 function line(x,y,color,w){let p=project(x),q=project(y);if(!p||!q)return;ctx.strokeStyle=color;ctx.lineWidth=w;ctx.beginPath();ctx.moveTo(...p);ctx.lineTo(...q);ctx.stroke()}
 h.joints.forEach((j,i)=>{
  const bone=k=>j[k]||j[Object.keys(j).find(n=>n.toLowerCase()===k.toLowerCase())];
  if($('bones').checked||!d.skins.some(m=>m.actor===d.actors[i]))for(const [name,parent] of Object.entries(d.parents))line(bone(name),bone(parent),i?'#ffc596':'#91e5ff',2);
  if($('contact').checked)for(const k of ['Lips','Eye_Left','Eye_Right','Nose']){let p=project(j[k]);if(!p)continue;ctx.fillStyle=i?'#ffbe7a':'#5ae2ff';ctx.beginPath();ctx.arc(...p,4,0,7);ctx.fill()}
 });
 if($('contact').checked)for(const l of h.lines)line(l.a,l.b,'#ff554c',6);
 const lips=h.joints.map(j=>j.Lips).filter(Boolean);
 $('clock').textContent=h.t.toFixed(2)+' s  ·  '+slider.value+'f  ·  '+(orbit?'Orbit':'Shot '+h.shot)+(lips.length==2?'  ·  Lips '+len(sub(...lips)).toFixed(1)+' cm':'');
 $('note').textContent=[...d.warnings,...h.lines.map(x=>x.label+' '+x.cm.toFixed(1)+' cm'),...(!gl?['WebGL 2 unavailable, showing bones']:[])].join('  ·  ');
}
function tick(t){if(!play)return;if(!last)last=t;let step=Math.floor((t-last)*d.fps/1000);if(step){slider.value=(+slider.value+step)%d.frames.length;last+=step*1000/d.fps;render()}requestAnimationFrame(tick)}
$('play').onclick=()=>{play=!play;last=0;$('play').textContent=play?'Pause':'Play';if(play)requestAnimationFrame(tick)};
$('prev').onclick=()=>{slider.stepDown();render()};$('next').onclick=()=>{slider.stepUp();render()};
$('reset').onclick=()=>{orbit=null;render()};document.oninput=render;
onkeydown=e=>{if(['Space','ArrowLeft','ArrowRight'].includes(e.code)){e.preventDefault();$(e.code=='Space'?'play':e.code=='ArrowLeft'?'prev':'next').click()}};
function start(){if(orbit)return;let h=d.frames[+slider.value],a=h.joints.map(j=>j.Head).filter(Boolean);orbit={at:a.length?mul(a.reduce(add),1/a.length):h.pos,yaw:h.yaw,pitch:h.pitch,distance:135}}
c.onpointerdown=e=>{start();c.setPointerCapture(e.pointerId)};
c.onpointermove=e=>{if(!c.hasPointerCapture(e.pointerId))return;let o=orbit;if(e.shiftKey){let a=o.yaw*rad;o.at=add(o.at,mul([Math.sin(a)*e.movementX,-Math.cos(a)*e.movementX,e.movementY],o.distance/c.clientWidth))}else{o.yaw+=.35*e.movementX;o.pitch=Math.max(-89,Math.min(89,o.pitch+.35*e.movementY))}render()};
c.onwheel=e=>{e.preventDefault();start();orbit.distance=Math.max(12,Math.min(1500,orbit.distance*Math.exp(e.deltaY*.001)));render()};render()
</script>
""";
}
