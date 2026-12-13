// A* Math · Quadratics — the ten investigations: their models, drawings and checks.
// Ported from the client's published chapter (script "FieldLab") unchanged, except that the controls' ranges and the
// values that can be pinned come from quadratics-labs.json (also used by the server to check saved progress), and the
// garden investigation also shows the length and the area graph y = x(10 − x), updated with the plan.
const FieldLab = (() => {
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const ink = '#263a60', blue = '#3858b5', green = '#147a69', gold = '#a15a13';
  const fmt = n => Number(n.toFixed(2)).toString().replace('-', '−');
  const number = (a, b, input, fallback) => Number.isInteger(input) && input >= a && input <= b ? input : fallback;
  const config = JSON.parse(document.getElementById('lab-data').textContent);
  const specs = config.params;
  function restore(id, raw = {}) {
    const data = {};
    for (const [k, [lo, hi, fallback]] of Object.entries(specs[id])) data[k] = number(lo, hi, raw[k], fallback);
    const possible = config.found[id] || [];
    data.found = possible.filter(x => Array.isArray(raw.found) && raw.found.includes(x));
    data.fired = id === 'sensor' && raw.fired === true;
    return data;
  }
  function range(id, data, k, label, unit = '', scale = 1) {
    const [lo,hi] = specs[id][k];
    return `<label class="slider"><span>${label}</span><output for="v-${k}">${fmt(data[k]/scale)}${unit}</output><input id="v-${k}" data-param="${k}" type="range" min="${lo}" max="${hi}" step="1" value="${data[k]}" aria-valuetext="${fmt(data[k]/scale)}${unit}"></label>`;
  }
  function options(d,k,values,label) {
    return `<fieldset class="switches"><legend>${label}</legend>${values.map(([v,name]) => `<button type="button" data-set="${k}" data-value="${v}" aria-pressed="${d[k]===v}">${name}</button>`).join('')}</fieldset>`;
  }
  function controls(id, d) {
    const r = (...args) => range(id,d,...args);
    switch(id) {
      case 'garden': return r('w',tr('Garden width'),' m');
      case 'mosaic': return r('p',tr('Width of each strip'),tr(' units'));
      case 'ball': return r('time',tr('Shutter time'),' s',10) + `<button class="text-button" id="play-flight" type="button">▷ ${tr('Watch the flight')}</button>`;
      case 'tracks': return r('x',tr('Survey position x'));
      case 'speed': return options(d,'u',[0,1,3,4,9,10].map(v=>[v,v]),tr('Trial value of u'));
      case 'tickets': return r('p',tr('Ticket price'),' GBP');
      case 'arch': return r('left',tr('Left edge'),' m') + r('right',tr('Right edge'),' m');
      case 'sensor': return options(d,'level',[[0,'0 m'],[1,'1 m'],[2,'5 m']],tr('Laser height')) + options(d,'guess',[[0,tr('0 points')],[1,tr('1 point')],[2,tr('2 points')]],tr('Your prediction'));
      case 'rail': return r('b',tr('Rail intercept b'));
      case 'fountain': return r('x',tr('Distance from nozzle'),' m');
    }
  }
  const line = (x,y,x2,y2,color,extra='') => `<line x1="${x}" y1="${y}" x2="${x2}" y2="${y2}" stroke="${color}" ${extra}/>`;
  const label = (x,y,txt,attrs='') => `<text x="${x}" y="${y}" text-anchor="middle" fill="${ink}" ${attrs}>${txt}</text>`;
  const dot = (x,y,c=blue,r=6) => `<circle cx="${x}" cy="${y}" r="${r}" fill="${c}" stroke="white" stroke-width="2"/>`;
  function svg(name, body, interaction='') {
    return `<svg viewBox="0 0 500 268" class="figure" role="img" aria-label="${name}" ${interaction}><title>${name}</title>${body}</svg>`;
  }
  function axes({bounds, xticks, yticks, xName='x', yName='y'}) {
    const [xmin,xmax,ymin,ymax] = bounds;
    const X = n => 42+(n-xmin)/(xmax-xmin)*432, Y = n => 226-(n-ymin)/(ymax-ymin)*192;
    let grid='';
    for(const x of xticks) grid+=line(X(x),34,X(x),226,'#dce5ef')+label(X(x),245,fmt(x));
    for(const y of yticks) grid+=line(42,Y(y),474,Y(y),'#dce5ef')+label(22,Y(y)+4,fmt(y));
    grid += line(42,Y(0),474,Y(0),'#92a4ba') + line(X(0),34,X(0),226,'#92a4ba') + label(462,263,xName) + label(51,19,yName,'style="text-anchor:start"');
    const curve = (fn,color,lo=xmin,hi=xmax,extra='')=>{
      const pts=Array.from({length:121},(_,i)=>{const x=lo+(hi-lo)*i/120;return `${X(x).toFixed(1)},${Y(fn(x)).toFixed(1)}`;});
      return `<polyline points="${pts.join(' ')}" fill="none" stroke="${color}" stroke-width="3.2" stroke-linecap="round" stroke-linejoin="round" ${extra}/>`;
    };
    return {X,Y,grid,curve, clip:body=>`<defs><clipPath id="graph-clip"><rect x="40" y="32" width="436" height="198"/></clipPath></defs><g clip-path="url(#graph-clip)">${body}</g>`,
      pointer:key=>`data-chart="${key}" data-min="${xmin}" data-max="${xmax}"`};
  }
  function garden(d) {
    const w=d.w,l=10-w;
    const beds = `<defs><pattern id="planting" width="17" height="19" patternUnits="userSpaceOnUse"><rect width="17" height="19" fill="#d7eade"/><path d="M3 16l8-11m-7 6 4 1m-1-5 1 3" stroke="#97ba9b" fill="none" stroke-width="1.4"/></pattern></defs>`;
    // Use one physical scale on both axes so that the drawing retains its aspect ratio.
    const scale=Math.min(39,174/Math.max(w,1),335/Math.max(l,1)),rw=l*scale,rh=w*scale,L=250-rw/2,T=123-rh/2;
    const fence=`<rect x="${L}" y="${T}" width="${rw}" height="${rh}" fill="url(#planting)" stroke="#376752" stroke-width="4" rx="2"/>`;
    let posts='';
    for(const a of [L,L+rw])for(const b of [T,T+rh])posts+=`<rect x="${a-3}" y="${b-3}" width="6" height="6" rx="1" fill="#76533a"/>`;
    const metrics=line(L,T+rh+15,L+rw,T+rh+15,green)+line(L,T+rh+11,L,T+rh+19,green)+line(L+rw,T+rh+11,L+rw,T+rh+19,green)+label(250,T+rh+33,`${l} m`)+label(L-26,T+rh/2+4,`${w} m`);
    const hx=250,hy=T+rh;
    const handle=`<g data-garden-handle=""><circle cx="${hx}" cy="${hy}" r="18" fill="transparent"/><circle cx="${hx}" cy="${hy}" r="11" fill="${blue}" stroke="white" stroke-width="2"/><path d="M${hx-3} ${hy-2}l3 -3 3 3 M${hx-3} ${hy+2}l3 3 3 -3" fill="none" stroke="white" stroke-width="1.8"/></g>`;
    return {image:svg(tr('Scale plan of the fenced garden with a movable fence post'),beds+fence+posts+metrics+handle), graph:gardenArea(w),
      stats:[[tr('Fence'), '20 m'],[tr('Length'),`${l} m`],[tr('Planted area'),`${w*l} m²`]]};
  }
  // The area for every width the slider allows, with this design marked: y = x(10 − x), largest at (5, 25).
  function gardenArea(w) {
    const f=x=>x*(10-x),a=axes({bounds:[0,10,0,30],xticks:[0,1,2,3,4,5,6,7,8,9,10],yticks:[0,5,10,15,20,25,30],xName:tr('width (m)'),yName:tr('area (m²)')});
    // The vertex is labelled above the curve; this design's point beside its dashed line, below the curve (above it
    // near the axis), so the two labels never overlap.
    const px=Math.min(450,Math.max(66,a.X(w)+(w<=5?-38:38))),py=f(w)>=8?a.Y(f(w))+20:a.Y(f(w))-12;
    const scene=a.curve(f,ink,0,10)+dot(a.X(5),a.Y(25),ink,5)+(w===5?'':label(a.X(5),a.Y(25)-12,'(5, 25)','class="vertex"'))
      +line(a.X(w),a.Y(0),a.X(w),a.Y(f(w)),green,'stroke-dasharray="3 4"')+dot(a.X(w),a.Y(f(w)),green,7)
      +label(px,py,`(${w}, ${f(w)})`,'data-garden-point="" font-weight="600"');
    return svg(tr('Area of the garden against its width: y = x(10 − x)'),a.grid+label(250,24,'y = x(10 − x)')+a.clip(scene),a.pointer('w'));
  }
  function mosaic(d) {
    const s=d.p*17, x=132,y=36, base=110;
    const rect=(l,t,w,h,c)=>`<rect x="${l}" y="${t}" width="${w}" height="${h}" fill="${c}" stroke="#fff" stroke-width="3"/>`;
    const tiles=rect(x,y,base,base,'#c3d5f4')+rect(x+base,y,s,base,'#a6d8c8')+rect(x,y+base,base,s,'#a6d8c8')+rect(x+base,y+base,s,s,'#f1d399');
    const words=label(x+base/2,y+base/2+6,'x²','class="large-label"')+label(x+base+s/2,y+base/2+4,`${d.p}x`)+label(x+base/2,y+base+s/2+4,`${d.p}x`)+label(x+base+s/2,y+base+s/2+4,d.p*d.p);
    return {image:svg(tr('Two strips added to the sides of a square'),tiles+words),stats:[[tr('Two strips'),`${2*d.p}x`],[tr('Corner'),tr('{0} units²',d.p*d.p)]]};
  }
  const height=t=>12+10*t-5*t*t, impact=1+Math.sqrt(85)/5;
  function ball(d) {
    const t=d.time/10,h=height(t);
    const a=axes({bounds:[0,3.2,-7,19],xticks:[0,1,2,3],yticks:[-5,0,5,10,15],xName:'t (s)',yName:'h (m)'});
    const paths=a.curve(height,blue,0,impact)+a.curve(height,blue,impact,3.2,'stroke-dasharray="4 6"')+line(a.X(t),a.Y(0),a.X(t),a.Y(h),gold,'stroke-dasharray="3 3"')+dot(a.X(t),a.Y(h),gold,7);
    return {image:svg(tr('Ball height against time'),a.grid+a.clip(paths),a.pointer('time')),stats:[[tr('Timer'),fmt(t)+' s'],[tr('Model height'),fmt(h)+' m']]};
  }
  function tracks(d) {
    const x=d.x, a=axes({bounds:[-2,4,-2,17],xticks:[-2,-1,0,1,2,3,4],yticks:[0,4,8,12,16]});
    const pins=d.found.map(v=>dot(a.X(v),a.Y(v*v),gold,9)).join('');
    const scene=a.curve(v=>v*v,blue)+a.curve(v=>2*v+3,green)+line(a.X(x),34,a.X(x),226,'#a0aab8','stroke-dasharray="3 5"')+dot(a.X(x),a.Y(x*x),blue)+dot(a.X(x),a.Y(2*x+3),green,4)+pins;
    return {image:svg(tr('A straight path and a curved path'),a.grid+a.clip(scene),a.pointer('x')),stats:[[tr('Curved path y'),fmt(x*x)],[tr('Straight path y'),fmt(2*x+3)]]};
  }
  function speed(d) {
    const u=d.u,r=Math.sqrt(u),cx=250;
    const cards=label(cx,36,'u = v²')+`<rect x="192" y="51" width="116" height="50" rx="12" fill="#dce7fa"/>`+label(cx,83,`u = ${u}`,'class="large-label"')+line(cx,101,142,153,blue)+line(cx,101,358,153,green)+dot(142,153,blue)+dot(358,153,green)+label(142,181,tr('← left branch'))+label(358,181,tr('right branch →'))+label(142,210,(r?'−':'')+fmt(r),'class="large-label"')+label(358,210,fmt(r),'class="large-label"');
    return {image:svg(tr('A squared velocity splits into two possible signs'),cards),stats:[[tr('Trial u'),u],['u² − 10u + 9',fmt(u*u-10*u+9)]]};
  }
  function tickets(d) {
    const a=axes({bounds:[0,19,0,550],xticks:[2,6,10,14,18],yticks:[0,100,200,300,400,500],xName:'p (£)',yName:tr('Revenue (£)')});
    let bars='';
    for(let p=2;p<=18;p++){const y=a.Y(p*(100-5*p));bars+=`<rect x="${a.X(p)-8}" y="${y}" width="16" height="${a.Y(0)-y}" rx="3" fill="${d.p===p?blue:'#b8cde7'}"/>`;}
    return {image:svg(tr('Predicted ticket revenue by price'),a.grid+bars,a.pointer('p')),stats:[[tr('Sales'),tr('{0} tickets',100-5*d.p)],[tr('Revenue'),'£'+d.p*(100-5*d.p)]]};
  }
  function arch(d) {
    const f=x=>9-(x-4)**2,a=axes({bounds:[0,8,0,10],xticks:[1,2,3,4,5,6,7],yticks:[0,3,5,7,9],xName:'x (m)',yName:'h (m)'});
    const zone=d.left<=d.right?`<rect x="${a.X(d.left)}" y="${a.Y(5)}" width="${a.X(d.right)-a.X(d.left)}" height="${a.Y(0)-a.Y(5)}" fill="#c6e6dc" opacity=".8"/>`:'';
    const scene=zone+a.curve(f,blue,1,7)+line(a.X(0),a.Y(5),a.X(8),a.Y(5),gold,'stroke-dasharray="5 4"')+dot(a.X(d.left),a.Y(f(d.left)),green)+dot(a.X(d.right),a.Y(f(d.right)),green);
    return {image:svg(tr('Bridge opening above the selected passage'),a.grid+a.clip(scene)),stats:[[tr('Left clearance'),f(d.left)+' m'],[tr('Right clearance'),f(d.right)+' m']]};
  }
  function sensor(d) {
    const level=[0,1,5][d.level], f=x=>(x-3)**2+1,a=axes({bounds:[0,6,-1,10],xticks:[0,1,2,3,4,5,6],yticks:[0,1,3,5,7,9]});
    const roots=level<1?[]:level===1?[3]:[1,5];
    const beam=d.fired?line(a.X(0),a.Y(level),a.X(6),a.Y(level),gold,'stroke-width="2"')+roots.map(x=>dot(a.X(x),a.Y(level),green)).join(''):'';
    return {image:svg(tr('Bowl cross-section and laser scan'),a.grid+a.clip(a.curve(f,blue)+beam)),stats:[[tr('Beam height'),level+' m'],[tr('Reflections'),d.fired?roots.length:tr('Awaiting scan')]]};
  }
  function rail(d) {
    const a=axes({bounds:[-2,4,-4,12],xticks:[-2,-1,0,1,2,3,4],yticks:[-4,0,4,8,12]});
    const v=1+d.b,roots=v<0?[]:v===0?[1]:[1-Math.sqrt(v),1+Math.sqrt(v)];
    const scene=a.curve(x=>x*x,blue)+a.curve(x=>2*x+d.b,green)+roots.map(x=>dot(a.X(x),a.Y(x*x),gold)).join('');
    return {image:svg(tr('Line and curve with their contact points'),a.grid+a.clip(scene)),stats:[[tr('Rail'),'y = 2x'+(d.b<0?' − ':' + ')+Math.abs(d.b)],[tr('Contact points'),roots.length]]};
  }
  function fountain(d) {
    const f=x=>4*x-.5*x*x,a=axes({bounds:[0,8,0,9],xticks:[0,2,4,6,8],yticks:[0,2,4,6,8],xName:'x (m)',yName:'h (m)'});
    const wall=`<rect x="${a.X(6)-5}" y="${a.Y(5)}" width="10" height="${a.Y(0)-a.Y(5)}" fill="#ac7551"/>`+label(a.X(6)+30,a.Y(5)+14,tr('Wall'));
    const scene=wall+a.curve(f,blue)+line(a.X(d.x),a.Y(0),a.X(d.x),a.Y(f(d.x)),green,'stroke-dasharray="3 4"')+dot(a.X(d.x),a.Y(f(d.x)),green);
    return {image:svg(tr('Fountain jet and the fixed wall'),a.grid+a.clip(scene),a.pointer('x')),stats:[[tr('Marker'),d.x+' m'],[tr('Jet height'),fmt(f(d.x))+' m']]};
  }
  const models={garden,mosaic,ball,tracks,speed,tickets,arch,sensor,rail,fountain};
  function collect(d,value,all,one,again,done) {
    const old=d.found.includes(value);
    if(!old)d.found.push(value);
    return d.found.length===all?[true,done]:[false,old?again:one];
  }
  function check(id,d) {
    switch(id) {
      case 'garden': {
        let area=d.w*(10-d.w);
        return area===24?[true,tr('Your {0} m × {1} m plan uses 20 m of fence and gives exactly 24 m².',d.w,10-d.w)]:[false,area===25?tr('The square gives 25 m². Make the sides slightly less equal.'):tr('Your area is {0} m². Bring the two side lengths closer together to increase it.',area)];
      }
      case 'mosaic': return d.p===3?[true,tr('Two 3x strips supply 6x. The missing corner is a 3 by 3 square.')]:[false,tr(d.p<3?'Your two strips supply {0}x. Widen them to reach 6x.':'Your two strips supply {0}x. Narrow them to reach 6x.',2*d.p)];
      case 'ball': return d.time===28?[true,tr('The ball lands between 2.8 and 2.9 seconds, closer to 2.8. You caught the nearest frame.')]:[false,d.time<28?tr('The ball is still above ground. Move the shutter time forward.'):tr('The model has passed ground level. Move the shutter back to the nearest tenth.')];
      case 'tracks': return d.x*d.x!==2*d.x+3?[false,tr('At x = {0}, the readings are {1} and {2}. Move to a position where they agree.',fmt(d.x),fmt(d.x*d.x),fmt(2*d.x+3))]:collect(d,d.x,2,tr('First crossing pinned. Find the other one.'),tr('This crossing is already on your map. Try the other side of the axis.'),tr('Both crossings pinned at (−1, 1) and (3, 9).'));
      case 'speed': return ![1,9].includes(d.u)?[false,tr('The calibration expression must return zero. Try a different u.')]:collect(d,d.u,2,tr('A zero has been stored. Find the other one.'),tr('You already stored this value. Try another candidate.'),tr('Both stored values, 1 and 9, make the calibration expression zero.'));
      case 'tickets': return d.p===10?[true,tr('Your £10 quote raises £500. Either neighbouring price raises £495.')]:[false,tr('Your quote raises £{0}. Try £{1} and see which way revenue moves.',d.p*(100-5*d.p),d.p+(d.p<10?1:-1))];
      case 'arch': {
        if(d.left>d.right)return [false,tr('The left edge lies to the right of the right edge. Put the smaller coordinate first.')];
        if(d.left<2||d.right>6)return [false,tr('Part of the passage has less than 5 m of clearance. Bring that edge inwards.')];
        if(d.left>2||d.right<6)return [false,tr('Your marked passage is safe but too narrow. Widen it to both points with exactly 5 m of clearance.')];
        return [true,tr('The entire interval from 2 m to 6 m has clearance of at least 5 m.')];
      }
      case 'sensor': {
        if(d.guess===-1)return [false,tr('Choose the predicted number of reflections before firing.')];
        d.fired=true;
        if(d.guess!==d.level)return [false,tr(d.level===1?'The scan found 1 distinct point. Compare the beam with the bottom of the bowl, then revise your prediction.':'The scan found {0} distinct points. Compare the beam with the bottom of the bowl, then revise your prediction.',d.level)];
        return collect(d,d.level,3,tr('Prediction confirmed. Choose another laser height.'),tr('This scan is recorded. Try a different height.'),tr('Three scans confirmed. A beam below, at and above the vertex gives 0, 1 and 2 reflections.'));
      }
      case 'rail': return d.b===-1?[true,tr('One contact. Moving the rail up splits it into two contacts and moving it down removes the contact.')]:[false,d.b<-1?tr('There is a gap between the line and the curve. Raise the rail.'):tr('The rail cuts through the curve twice. Lower it until those points coincide.')];
      case 'fountain':return d.x===6?[true,tr('The gauge reads 6 m at the wall. Compare that with the 5 m wall height.')]:[false,tr('Your gauge is at x = {0} m. Move it to the wall at x = 6 m.',d.x)];
    }
  }
  return {restore,controls,models,check,specs};
})();
