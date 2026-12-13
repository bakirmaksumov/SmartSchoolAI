// A* Math · Quadratics — the chapter's reading slides, worked examples and checked questions.
// Ported from the client's published chapter (A-Math/dist/client/quadratics-chapter.html, script "Study") with its
// text, checking rules and first-attempt scoring unchanged. Only the storage differs: the state lives in the
// student's server-side progress (progress.js); Study.use() hands it in and reports each change.
const Study = (() => {
  const data=JSON.parse(document.getElementById('study-data').textContent);
  const $=id=>document.getElementById(id);
  const tr=(s,...a)=>window.t?window.t(s,...a):s.replace(/\{(\d+)\}/g,(_,i)=>a[i]);
  let state={answers:{},steps:{},notes:{}}, notify=()=>{};
  // The saved lesson state (shared with the investigations) and the function told about each change:
  // "now" when something is checked or revealed, "soft" for typing and choosing.
  function use(shared,onChange){
    state=shared;notify=onChange||notify;
    for(const field of ['answers','steps','notes']) {
      if(!state[field] || typeof state[field]!=='object' || Array.isArray(state[field]))state[field]={};
    }
  }
  const save=(kind='soft')=>notify(kind);
  const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const activityTypes=[['theory','Theory'],['worked','Worked example'],['lab','Investigation'],['practice','Practice'],['error','Error analysis']];
  function outline(cases){
    const slides=[{kind:'intro',label:'Quadratics · Chapter overview'},{kind:'vocab',label:'Mathematical vocabulary'},{kind:'warmup',label:'Warm-up'}];
    data.units.forEach((u,i)=>activityTypes.forEach(([kind,label])=>slides.push({kind,unit:i,label:'1.'+(i+1)+' · '+cases[i].topic+' / '+label})));
    slides.push({kind:'reference',label:'Formula and method sheet'},{kind:'lab',unit:9,label:'Final investigation · Fountain'},{kind:'quiz',label:'Chapter exit test'});
    return slides;
  }
  const answers=new Map();
  data.warmup.forEach((q,i)=>answers.set('warm-'+i,q));
  data.units.forEach((u,i)=>{
    u.practice.forEach((q,j)=>answers.set('p-'+i+'-'+j,q));
    answers.set('hw-'+i,u.exit);answers.set('e-'+i,u.error[2]);answers.set('exam-'+i,u.exit);
  });
  function record(id){
    const old=state.answers[id]||{},q=answers.get(id);
    const r={inputs:(q.labels||[]).map((_,j)=>typeof old.inputs?.[j]==='string'?old.inputs[j].slice(0,32):''),
      pick:Number.isInteger(old.pick)&&q.options?.[old.pick]!==undefined?old.pick:-1,
      status:['ok','wrong','empty'].includes(old.status)?old.status:'',
      first:typeof old.first==='boolean'?old.first:null,show:!!old.show};
    state.answers[id]=r;return r;
  }
  function rational(raw){
    const s=String(raw).trim().replace(/−/g,'-').replace(',','.');
    let m=/^([+-]?\d+)\s*\/\s*([+-]?\d+)$/.exec(s);
    if(m)return BigInt(m[2])===0n?null:[BigInt(m[1]),BigInt(m[2])];
    m=/^([+-]?)(\d*)(?:\.(\d*))?$/.exec(s);
    if(!m||(!m[2]&&!m[3]))return null;
    const tail=m[3]||'';
    return [BigInt((m[1]==='-'?'-':'')+(m[2]||'0')+tail),10n**BigInt(tail.length)];
  }
  function assess(q,r){
    if(q.options)return r.pick<0?'empty':r.pick===q.key?'ok':'wrong';
    const given=r.inputs.map(rational),targets=q.answers.map(rational);
    if(given.some(v=>!v))return 'empty';
    const same=(a,b)=>a[0]*b[1]===a[1]*b[0];
    if(!q.unordered)return given.every((v,i)=>same(v,targets[i]))?'ok':'wrong';
    const left=targets.slice();
    for(const v of given){const n=left.findIndex(t=>same(v,t));if(n===-1)return 'wrong';left.splice(n,1);}
    return 'ok';
  }
  const unitStart=i=>3+i*5;
  const pageLink=(i,txt)=>`<a class="study-link" href="#s-${i+1}">${txt}</a>`;
  function heading(top,title,description=''){
    return `<header><p class="kicker">${top}</p><h1 id="title" tabindex="-1">${title}</h1>${description?`<p class="brief">${description}</p>`:''}</header>`;
  }
  function panel(title,body){return `<section class="reading-card"><h2>${title}</h2><p>${body}</p></section>`;}
  function quizScore(){
    const attempts=data.units.map((_,i)=>record('exam-'+i).first).filter(x=>x!==null);
    return tr('First-attempt score {0} / 9 · {1} of 9 answered',attempts.filter(Boolean).length,attempts.length);
  }
  function question(id,num){
    const q=answers.get(id),r=record(id),locked=id.startsWith('exam-')&&r.first===null;
    const fields=q.options?`<div class="picks">${q.options.map((t,i)=>`<button type="button" class="pick" data-study-pick="${i}" aria-pressed="${r.pick===i}"><span class="letter">${String.fromCharCode(65+i)}</span>${t}</button>`).join('')}</div>`:
      `<div class="study-inputs">${q.labels.map((label,i)=>`<label>${label}<input type="text" maxlength="32" autocomplete="off" spellcheck="false" data-field="${i}" value="${esc(r.inputs[i])}"></label>`).join('')}</div>`;
    const feedback=r.status==='ok'?tr('Correct.')+' '+q.solution:r.status==='wrong'?tr('Try again.')+' '+q.hint:q.options?tr('Choose an answer first.'):tr('Enter a number or fraction in every box.');
    return `<form data-study-question="${id}" class="study-question"><h3>${num?num+'. ':''}${q.prompt}</h3>${fields}<div class="actions"><button type="submit" class="secondary">${tr('Check answer')}</button>${locked?'':`<button type="button" class="text-button" data-study-solution aria-expanded="${r.show}">${r.show?tr('Hide solution'):tr('Show solution')}</button>`}</div><p class="feedback ${r.status==='ok'?'good':''}" role="status" ${r.status?'':'hidden'}>${r.status?feedback:''}</p>${r.show&&!locked?`<p class="study-solution">${q.solution}</p>`:''}</form>`;
  }
  function topicLinks(cases){
    return `<div class="topic-menu">${cases.slice(0,9).map((c,i)=>pageLink(unitStart(i),'§1.'+(i+1)+' · '+c.topic)).join('')}</div>`;
  }
  function illustration(form){
    const X=x=>42+(x+0.5)*62,Y=y=>151-y*29;
    let grid='',curve='';
    for(let x=0;x<=4;x++){grid+=`<path d="M${X(x)} 19V192"/>`;grid+=`<text x="${X(x)}" y="211">${x}</text>`;}
    for(let y=-1;y<=4;y++){grid+=`<path d="M38 ${Y(y)}H356"/>`;grid+=`<text x="22" y="${Y(y)+4}">${y}</text>`;}
    for(let i=0;i<=72;i++){const x=-.25+i/16;curve+=(i?'L':'M')+X(x).toFixed(1)+' '+Y((x-2)**2-1).toFixed(1)+' ';}
    const pts=[[[0,3]],[[1,0],[3,0]],[[2,-1]]][form];
    return `<svg class="overview-graph" viewBox="0 0 385 222" role="img" aria-label="${tr(['Parabola with highlighted vertical intercept','Parabola with highlighted roots','Parabola with highlighted vertex'][form])}"><g class="grid">${grid}</g><path class="axes" d="M38 ${Y(0)}H356 M${X(0)} 16V192"/><text x="363" y="${Y(0)+4}">x</text><text x="${X(0)+8}" y="18">y</text><path class="curve" d="${curve}"/>${pts.map(([x,y])=>`<circle cx="${X(x)}" cy="${Y(y)}" r="6"/>`).join('')}</svg>`;
  }
  function forms(){
    const n=Number.isInteger(state.form)&&state.form>=0&&state.form<3?state.form:0;
    const f=data.forms[n];
    return `<div class="opening-model"><div><h2>${tr('One parabola, three forms')}</h2><div class="actions">${data.forms.map((v,i)=>`<button class="pick" type="button" data-form="${i}" aria-pressed="${i===n}">${v[0]}</button>`).join('')}</div><p class="rule">${f[1]}</p><p>${f[2]}</p></div>${illustration(n)}</div>`;
  }
  function work(unit){
    const u=data.units[unit],count=Math.min(u.steps.length,Math.max(0,Number(state.steps[unit])||0));
    return `<section class="reading-card"><p class="eyebrow">${tr('Question')}</p><h2>${u.problem}</h2><ol class="worked-list">${u.steps.slice(0,count).map(([step,why])=>`<li><div class="equation">${step}</div><p>${why}</p></li>`).join('')}</ol><div class="actions"><button class="primary" type="button" data-step="one" ${count===u.steps.length?'disabled':''}>${count===u.steps.length?tr('Solution complete'):(count?tr('Reveal next step'):tr('Reveal first step'))}</button><button class="text-button" data-step="all" ${count===u.steps.length?'disabled':''}>${tr('Show all steps')}</button>${count?`<button class="text-button" data-step="reset">${tr('Start again')}</button>`:''}</div></section>`;
  }
  function render(s,cases,labCount){
    const i=s.unit,u=data.units[i],c=cases[i],prefix=c?tr('Pure Mathematics 1')+' · §1.'+(i+1)+' / ':tr('Pure Mathematics 1')+' / ';
    switch(s.kind){
      case 'intro':return heading(tr('Pure Mathematics 1')+' · '+tr('Chapter {0}',1),tr('Quadratics'),tr('A quadratic can describe the shape of a water jet, the width of a safe passage or the price that maximises ticket revenue. Explore how the same equation reveals different information when you change its form.'))+`<div id="opening">${forms()}</div><section class="reading-card"><h2>${tr('Explore the nine topics')}</h2>${topicLinks(cases)}</section>`;
      case 'vocab':return heading(prefix+tr('Vocabulary'),tr('Speak the language of quadratics'),tr('Read the mathematical example on each card. Explain the term in your own words, then open the card to compare.'))+`<div class="readgrid">${data.vocab.map(([term,ex,definition])=>`<details class="reading-card"><summary><strong>${term}</strong><span class="vocab-equation">${ex}</span></summary><p>${definition}</p></details>`).join('')}</div>`;
      case 'warmup':return heading(prefix+tr('Before you start'),tr('Three checks before solving'),tr('Expansion, signed arithmetic and factor pairs will appear throughout the chapter.'))+data.warmup.map((_,j)=>question('warm-'+j,j+1)).join('');
      case 'theory':return heading(prefix+tr('Theory'),u.concept,c.topic)+`<div class="rule">${u.rule}</div><div class="readgrid">${u.ideas.map(([t,b])=>panel(t,b)).join('')}</div>`;
      case 'worked':return heading(prefix+tr('Worked example'),u.worked,tr('Write your first line before revealing the solution. Each step explains the choice behind it.'))+`<div id="worked-content">${work(i)}</div>`;
      case 'homework':return heading(prefix+tr('Homework'),c.topic,tr('Solve the question, then check your answer.'))+question('hw-'+i);
      case 'practice':return heading(prefix+tr('Independent practice'),c.topic,tr('Solve on paper, then submit each answer. For a pair of roots, either order is accepted.'))+u.practice.map((_,j)=>question('p-'+i+'-'+j,j+1)).join('');
      case 'error':return heading(prefix+tr('Error analysis'),u.error[0],tr('Read this piece of student reasoning. Find the step that needs to change.'))+`<blockquote class="student-work">${u.error[1]}</blockquote>`+question('e-'+i)+`<label class="reading-card reflection">${tr('Explain the correction in your own words')}<textarea id="study-note" maxlength="2000" placeholder="${tr('My correction is…')}">${esc(state.notes[i])}</textarea><small>${tr('Your notes are saved with your progress.')}</small></label>`;
      case 'reference':return heading(prefix+tr('Revision'),tr('Choose the right method'),tr('Use the form of the equation and the information you need to choose a starting point.'))+window.AMathMath.keyPoints(data.keyPoints,data.keyPointsSource)+`<div class="readgrid">${data.units.map((v,j)=>`<section class="reading-card"><h2>${cases[j].topic}</h2><div class="equation">${v.rule}</div>${pageLink(unitStart(j),tr('Revisit the theory →'))}</section>`).join('')}</div>`;
      case 'quiz':return heading(prefix+tr('Chapter exit test'),tr('Apply the nine methods'),tr('Try one fresh question from each topic. The score records the first submitted answer. After an attempt, you can review the solution and retry.'))+`<div class="quiz-score" role="status" id="quiz-count">${quizScore()}</div><p class="minor-note">${tr('Investigations completed: {0} / 10',labCount)}</p>`+data.units.map((_,j)=>question('exam-'+j,j+1)).join('');
    }
  }
  function bind(container,currentSlide) {
    function replace(form){
      const id=form.dataset.studyQuestion,rank=Array.from(container.querySelectorAll('form[data-study-question]')).indexOf(form)+1;
      form.outerHTML=question(id,id.startsWith('e-')?0:rank);
      return container.querySelector(`[data-study-question="${id}"]`);
    }
    container.addEventListener('input',e=>{
      const el=e.target;
      if(el.id==='study-note'){state.notes[currentSlide().unit]=el.value;save();}
      if(el.dataset.field===undefined)return;
      const form=el.closest('form'),r=record(form.dataset.studyQuestion);r.inputs[Number(el.dataset.field)]=el.value;r.status='';
      form.querySelector('[role=status]').hidden=true;save();
    });
    container.addEventListener('submit',e=>{
      const form=e.target.closest('[data-study-question]');if(!form)return;
      e.preventDefault();const id=form.dataset.studyQuestion,q=answers.get(id),r=record(id);
      r.status=assess(q,r);if(r.first===null&&r.status!=='empty')r.first=r.status==='ok';save('now');
      replace(form).querySelector('[type=submit]').focus({preventScroll:true});if($('quiz-count'))$('quiz-count').textContent=quizScore();
    });
    container.addEventListener('click',e=>{
      const b=e.target.closest('button');if(!b)return;
      if(b.dataset.form!==undefined){state.form=Number(b.dataset.form);$('opening').innerHTML=forms();$('opening').querySelector('[aria-pressed=true]').focus({preventScroll:true});save();return;}
      if(b.dataset.step){
        const i=currentSlide().unit,max=data.units[i].steps.length;
        state.steps[i]=b.dataset.step==='all'?max:b.dataset.step==='reset'?0:Math.min(max,(Number(state.steps[i])||0)+1);
        $('worked-content').innerHTML=work(i);$('worked-content').querySelector('button:not(:disabled)')?.focus({preventScroll:true});save('now');return;
      }
      const form=b.closest('[data-study-question]');if(!form)return;
      const r=record(form.dataset.studyQuestion);
      if(b.dataset.studyPick!==undefined){
        r.pick=Number(b.dataset.studyPick);r.status='';
        form.querySelectorAll('[data-study-pick]').forEach(btn=>btn.setAttribute('aria-pressed',String(btn===b)));
        form.querySelector('[role=status]').hidden=true;save();
      }else if(b.hasAttribute('data-study-solution')){r.show=!r.show;save();replace(form).querySelector('[data-study-solution]').focus({preventScroll:true});}
    });
  }
  return {outline,render,bind,use,assess,answers};
})();
