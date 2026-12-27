// NEXORA V5. Immutable master contours; cubic subdivision reveals the actual front surface.
const clamp=x=>Math.max(0,Math.min(1,Number.isFinite(x)?x:0));
const smooth=x=>{x=clamp(x);return x*x*(3-2*x)};
const mix=(a,b,t)=>a.map((v,i)=>v+(b[i]-v)*t);
const T=[0,.12,.46,.64,1.10,1.27,1.60],P=[0,.035,.28,.39,.69,.78,1];
function progress(t){if(t<=0)return 0;if(t>=1.6)return 1;const sec=T.slice(1).map((v,i)=>(P[i+1]-P[i])/(v-T[i]));const slope=[0,...sec.slice(1).map((v,i)=>2*v*sec[i]/(v+sec[i])),0];let i=T.findIndex(v=>v>t)-1;let h=T[i+1]-T[i],x=(t-T[i])/h;return clamp((2*x*x*x-3*x*x+1)*P[i]+(x*x*x-2*x*x+x)*h*slope[i]+(-2*x*x*x+3*x*x)*P[i+1]+(x*x*x-x*x)*h*slope[i+1]);}
const xy=p=>p.map(x=>+x.toFixed(5)).join(' ');
const pt=(x,y)=>[x,y];
function split(c,t){let a=mix(c[0],c[1],t),b=mix(c[1],c[2],t),d=mix(c[2],c[3],t),e=mix(a,b,t),f=mix(b,d,t);return [c[0],a,e,mix(e,f,t)];}
const C=c=>'C '+c.slice(1).map(xy).join(' '), L=p=>'L '+xy(p), M=p=>'M '+xy(p);
const rev=c=>[...c].reverse();
const tail=(c,t)=>rev(split(rev(c),1-t));
const sub=(c,a,b)=>split(tail(c,a),(b-a)/(1-a));
const line=(a,b)=>[a,mix(a,b,1/3),mix(a,b,2/3),b];
const U1=[[16,110],[16,84],[35,65],[59,49]],U2=[[59,49],[80,35],[98,42],[115,58]],U3=[[276,218],[292,234],[304,231],[304,213]];
const I1=[[16,110],[16,86],[33,88],[51,106]],I2=[[209,263],[226,279],[242,283],[261,274]],I3=[[261,274],[283,264],[304,242],[304,213]];
// Outer edge from the exact V2 highlight path, not a rescaled glyph.
const E1=[[17,110],[17,85],[35,66],[59,50]],E2=[[59,50],[80,36],[98,43],[115,59]],E3=[[276,219],[292,235],[303,231],[303,213]];
const ratio=(p,a,b)=>clamp((p-a)/(b-a));
function two(c1,c2,q,cut=.52){return q<=cut?[split(c1,q/cut)]:[c1,split(c2,(q-cut)/(1-cut))];}
const curvePath=cs=>cs.map(C).join(' '), revPath=cs=>cs.slice().reverse().map(c=>C(rev(c))).join(' ');
// Fold 1 begins from the actual curved material seam, then changes to a transverse cut.
// This avoids the V3 vertical x-clipping needle. Fold 2 closes using both original rails.
function front(p){if(p<=.28)return null;let top='',bottom='',edge='',head='',a,b;
 if(p<.39){let q=ratio(p,.28,.39),lower=[sub(I1,0,.35),sub(I1,.35,.72),sub(I1,.72,1)],upper=[U1,U2,line(U2[3],I1[3])];
  // Interpolate the actual shared seam into the two outer Beziers and the outgoing cross-section.
  // The head is a broad curved fold, not a narrow triangle growing from the leftmost tip.
  const grow=lower.map((c,i)=>c.map((v,j)=>mix(v,upper[i][j],q)));
  a=grow[2][0];b=grow[2][3];top=M(U1[0])+curvePath(grow);head='';bottom=C(rev(I1));edge=M(E1[0])+C(E1)+C(E2);
  return {path:top+bottom+' Z',edge,clipEdge:true,head:M(grow[2][0])+C(grow[2]),foldHead:M(grow[0][0])+C(grow[0])+C(grow[1]),foldFade:1-q,width:Math.hypot(a[0]-b[0],a[1]-b[1]),a,b};
 }else if(p<.69){let q=ratio(p,.39,.69);a=mix(U2[3],U3[0],q);b=mix(I1[3],I2[0],q);top=M(U1[0])+C(U1)+C(U2)+L(a);head=L(b);bottom=L(I1[3])+C(rev(I1));edge=M(E1[0])+C(E1)+C(E2)+L(mix(E2[3],E3[0],q));
 }else if(p<.78){let q=ratio(p,.69,.78),up=split(U3,q),lo=two(I2,I3,q,.48);a=up[3];b=lo.at(-1)[3];top=M(U1[0])+C(U1)+C(U2)+L(U3[0])+C(up);head=L(b);bottom=revPath(lo)+L(I1[3])+C(rev(I1));edge=M(E1[0])+C(E1)+C(E2)+L(E3[0])+C(split(E3,q));
 }else{return {full:true,edge:M(E1[0])+C(E1)+C(E2)+L(E3[0])+C(E3),head:'',width:0};}
 return {path:top+head+bottom+' Z',edge,head:M(a)+head,width:Math.hypot(a[0]-b[0],a[1]-b[1]),a,b};}
function half(a,b,c){let pts=[[-8,-8],[328,-8],[328,328],[-8,328]],out=[];for(let i=0;i<pts.length;i++){let s=pts[i],e=pts[(i+1)%pts.length],ds=a*s[0]+b*s[1]-c,de=a*e[0]+b*e[1]-c;if(ds<=0)out.push(s);if((ds<=0)!=(de<=0)){let f=ds/(ds-de);out.push(mix(s,e,f));}}return out;}
const poly=pts=>pts.length?`<polygon points="${pts.map(p=>xy(p)).join(' ')}"/>`:'';
function post(p,i){let q=i===0?ratio(p,0,.28):ratio(p,.715,1),x0=i===0?16:226,x1=i===0?92:304;let y0=i===0?286-211*q:247-175*q,y1=i===0?242-167*q:247-218*q;let slope=(y1-y0)/(x1-x0),a=slope,b=-1,c=-(y0-slope*x0);return {q,a,b,c,poly:half(a,b,c),head:[pt(x0,y0),pt(x1,y1)]};}
function symbol(p,flow='B',diag=false){p=clamp(p);if(p===1&&!diag)return MASTER.body;if(p===0&&!diag)return '';let left=post(p,0),right=post(p,1),f=front(p);let d=MASTER.defs+`<defs><clipPath id="cutL">${poly(left.poly)}</clipPath><clipPath id="cutR">${poly(right.poly)}</clipPath><clipPath id="masterF">${MASTER.faces[2].replace(/<\/?g[^>]*>/g,'')}</clipPath>${f&&!f.full?`<clipPath id="partialF"><path d="${f.path}"/></clipPath>`:''}</defs>`;
 const edgeAttrs='fill="none" stroke="#D7CBFF" stroke-width="1.7" stroke-opacity=".72" stroke-linejoin="round"';
 const active=flow==='B'&&p>0&&p<1;
 const energy=active?.25*smooth(p/.035)*smooth((1-p)/.055):0;
 function postGlint(o,id,face,alpha,color){
  if(alpha<=0||o.q<=0||o.q>=1)return '';
  d+=`<defs><clipPath id="glintFace${id}">${face.replace(/<\/?g[^>]*>/g,'')}</clipPath></defs>`;
  return `<g clip-path="url(#cut${id})"><path d="${M(o.head[0])}${L(o.head[1])}" fill="none" stroke="${color}" stroke-width="2.5" stroke-opacity="${alpha}" clip-path="url(#glintFace${id})"/></g>`;
 }
 let content=`${left.q>0?`<g clip-path="url(#cutL)">${MASTER.faces[0]}</g>`:''}`;
 if(left.q>0)content+=`<path d="M17 285 L17 110" ${edgeAttrs} clip-path="url(#cutL)"/>`;
 content+=postGlint(left,'L',MASTER.faces[0],energy*(1-smooth((p-.25)/.03)),'#D7CBFF');
 if(right.q>0)content+=`<g clip-path="url(#cutR)">${MASTER.faces[1]}</g>`;
 // Fade the right-edge light in behind the foreground fold, rather than switching abruptly.
 content+=postGlint(right,'R',MASTER.faces[1],energy*smooth((p-.745)/.055),'#B9E8FA');
 content+=f?f.full?MASTER.faces[2]:`<path d="${f.path}" fill="url(#mf)" clip-path="url(#masterF)"/>`:'';
 if(f)content+=`<path d="${f.edge}" ${edgeAttrs} ${f.clipEdge?'clip-path="url(#partialF)"':''}/>`;
 if(right.q>0)content+=`<path d="M226 166 L226 105 C226 82 236 68 255 57 L303 33 L303 213" ${edgeAttrs} clip-path="url(#cutR)"/>`;
 if(active&&f&&!f.full&&f.width>1){let w=2.2*Math.min(1,f.width/22),opacity=energy*smooth((p-.28)/.035)*(1-smooth((p-.745)/.035));content+=`<g clip-path="url(#masterF)"><path d="${f.head}" stroke="#E3DAFF" stroke-width="${w}" stroke-opacity="${opacity}" fill="none" stroke-linecap="round" clip-path="url(#partialF)"/>${f.foldHead?`<path d="${f.foldHead}" stroke="#E3DAFF" stroke-width="${w}" stroke-opacity="${opacity*f.foldFade}" fill="none" clip-path="url(#partialF)"/>`:""}</g>`;}
 if(diag){let o=p<.28?left:p<.78&&f&&!f.full?f:right;let h=o===f?f.head:M(o.head[0])+L(o.head[1]);content+=`<g stroke="#65C8F5" fill="none" stroke-width="1.2" stroke-dasharray="3 4"><path d="${M(U1[0])+C(U1)+C(U2)+L(U3[0])+C(U3)}"/><path d="${M(I1[0])+C(I1)+L(I2[0])+C(I2)+C(I3)}"/></g><path d="${h}" stroke="#FF9A65" fill="none" stroke-width="1.8"/>`;}
 return d+content;}
const durations={symbol:1.8,wordmark:2.3,lockup:2.8,express:.9};
// A single directional wave passes through the original Refined outlines.
// Local reveal / light coordinate: x + k*y. Static geometry never changes.
const glyphTiming={wordmark:{start:1.40,step:.088,length:.46},lockup:{start:1.58,step:.088,length:.46}};
function glyphs(t,mode,light){
 const start=mode==='wordmark'?1:0, timing=glyphTiming[mode]||glyphTiming.lockup;
 const base=light?'#191B24':'#F2F4F8',k=.24,H=56;
 return MASTER.glyphs.slice(start).map(([x,attrs],i)=>{
  const offset=Number(x)-(start?91:0),w=MASTER.widths[i+start];
  const u=clamp((t-timing.start-i*timing.step)/timing.length);
  if(u===0)return '';
  const g=`<path ${attrs.replace('#F2F4F8',base)}/>`;
  if(u===1)return `<g transform="translate(${offset} 0)">${g}</g>`;
  // Reveal reaches the far corner before the light finishes moving out of the letter.
  const extent=w+k*H,depth=25;
  const front=(extent+depth)*smooth(u),cut=Math.min(extent,front);
  const shift=1-smooth(clamp(u/.84)),dx=-2.6*shift,dy=4.5*shift;
  const v=1+k*k,headX=front/v,tailX=(front-depth)/v;
  const gradient=`<linearGradient id="wave${i}" gradientUnits="userSpaceOnUse" x1="${tailX}" y1="${k*tailX}" x2="${headX}" y2="${k*headX}"><stop offset="0" stop-color="${base}"/><stop offset=".35" stop-color="${light?'#4D426C':'#E3D9FF'}"/><stop offset=".70" stop-color="${light?'#7547DF':'#A18AF9'}"/><stop offset="1" stop-color="${light?'#2351B7':'#9ADCF8'}"/></linearGradient>`;
  const shape=`<polygon points="-20,-1 ${cut+k},-1 ${cut-k*(H+1)},${H+1} -20,${H+1}"/>`;
  // Clamp clip to exact glyph contour; no outside glow, no whole-word fade.
  return `<g transform="translate(${offset} 0)"><defs>${gradient}<clipPath id="glyph${i}">${shape}</clipPath></defs><g transform="translate(${dx} ${dy})" clip-path="url(#glyph${i})"><path ${attrs.replace('#F2F4F8',`url(#wave${i})`)}/></g></g>`;
 }).join('');
}
function frame(t,mode='wordmark',flow='B',light=false,diag=false,transparent=false){const duration=durations[mode]||2.3;t=Math.max(0,Math.min(duration,t));let p=progress(mode==='express'?2*t:t),g=symbol(p,flow,diag),bg=light?'#F2F4F8':'#0C0D12';let scene='';
 // Optical alignment: cap height 80.08, mark visible height 92.4, aligned by ink centre.
 // N to E spacing equals the median of the original Refined letter gaps (about 18 units).
 if(mode==='wordmark'){scene=`<g transform="translate(226.19 279.34) scale(.364)">${g}</g><g transform="translate(355 297.46) scale(1.43)">${glyphs(t,mode,light)}</g>`;}else if(mode==='lockup'){scene=`<g transform="translate(440 75) scale(1)">${g}</g><g transform="translate(340 410) scale(1)">${glyphs(t,mode,light)}</g>`;let q=smooth((t-2.22)/.30);if(q>0)scene+=`<defs><clipPath id="tag"><rect x="350" y="484" width="${500*q}" height="35"/></clipPath></defs><text x="600" y="505" text-anchor="middle" font-family="sans-serif" font-size="14" letter-spacing="5" fill="${light?'#191B24':'#A18AF9'}" clip-path="url(#tag)">YOUR SYSTEM. YOUR WAY.</text>`;}else scene=`<g transform="translate(380 119) scale(1.375)">${g}</g>`;
 return `<svg xmlns="http://www.w3.org/2000/svg" width="1920" height="1080" viewBox="0 0 1200 675">${transparent?'':`<rect width="1200" height="675" fill="${bg}"/>`}${scene}</svg>`;}
