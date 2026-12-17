let csrf='';
let refreshTimer=null;
const sessions=new Map();
const controlSessions=new Map();
const objectUrls=new Map();
const grid=document.getElementById('tvGrid');
const message=document.getElementById('tvMessage');
const loginPanel=document.getElementById('tvLogin');
const content=document.getElementById('tvContent');
function sayLogin(t){document.getElementById('tvLoginMessage').textContent=t;}
async function api(url,options={}){
 const method=(options.method||'GET').toUpperCase();
 const headers=new Headers(options.headers||{});
 if(method!=='GET'&&method!=='HEAD')headers.set('X-WorkWatch-CSRF',csrf);
 const r=await fetch(url,{...options,method,headers,credentials:'same-origin',cache:'no-store'});
 if(r.status===401){await signedOut('Session expired. Sign in again.');}
 return r;
}
async function signedOut(reason){
 if(refreshTimer)clearInterval(refreshTimer);
 refreshTimer=null;
 for(const id of [...sessions.keys()])stopPolling(id);
 for(const s of controlSessions.values())if(s.timer)clearInterval(s.timer);
 for(const id of objectUrls.keys()){
  const url=objectUrls.get(id);
  if(url)URL.revokeObjectURL(url);
 }
 objectUrls.clear();
 sessions.clear();
 controlSessions.clear();
 csrf='';
 content.hidden=true;loginPanel.hidden=false;
 document.getElementById('tvSignOut').hidden=true;
 sayLogin(reason||'Sign in to continue.');
}
function signedIn(user){
 if(user.role!=='Administrator'){signedOut('This TV viewer requires an Administrator account.');return;}
 csrf=user.csrfToken||'';
 if(!csrf){signedOut('The server did not provide a session protection token.');return;}
 loginPanel.hidden=true;content.hidden=false;document.getElementById('tvSignOut').hidden=false;
 loadDevices();
 if(refreshTimer)clearInterval(refreshTimer);
 refreshTimer=setInterval(loadDevices,15000);
}
async function checkSession(){
 try{const r=await fetch('/api/auth/session',{credentials:'same-origin',cache:'no-store'});if(!r.ok){await signedOut('Sign in to access the TV viewer.');return;}signedIn(await r.json());}
 catch{await signedOut('Could not reach WorkWatch.');}
}
document.getElementById('tvLoginButton').addEventListener('click',async()=>{
 const username=document.getElementById('tvUsername').value.trim();
 const password=document.getElementById('tvPassword').value;
 if(!username||!password){sayLogin('Enter your username and password.');return;}
 sayLogin('Signing in…');
 try{const r=await fetch('/api/auth/login',{method:'POST',headers:{'Content-Type':'application/json'},credentials:'same-origin',cache:'no-store',body:JSON.stringify({username,password})});const data=await r.json().catch(()=>({}));if(!r.ok)throw new Error(data.error||'Sign in failed.');signedIn(data);}
 catch(e){sayLogin(e.message);}
});
document.getElementById('tvPassword').addEventListener('keydown',e=>{if(e.key==='Enter')document.getElementById('tvLoginButton').click();});
document.getElementById('tvSignOut').addEventListener('click',async()=>{
 for(const [deviceId,s] of [...sessions]){try{await api('/api/screen-share/sessions/'+encodeURIComponent(s.id)+'/stop',{method:'POST'});}catch{}stopPolling(deviceId);}
 for(const s of controlSessions.values()){
  if(s.timer)clearInterval(s.timer);
  try{await api('/api/tv-control/sessions/'+encodeURIComponent(s.id)+'/stop',{method:'POST'});}catch{}
 }
 sessions.clear();
 controlSessions.clear();
 try{await api('/api/auth/logout',{method:'POST'});}catch{}
 await signedOut('You have signed out.');
});
document.getElementById('tvFullscreen').addEventListener('click',async()=>{
 try{if(!document.fullscreenElement)await document.documentElement.requestFullscreen();else await document.exitFullscreen();}
 catch{message.textContent='Full-screen mode is unavailable in this TV browser.';}
});
document.getElementById('tvRefresh').addEventListener('click',loadDevices);
function setImage(id,blob){
 const old=objectUrls.get(id);const url=URL.createObjectURL(blob);objectUrls.set(id,url);
 const img=document.querySelector('[data-frame="'+CSS.escape(id)+'"]');
 if(img)img.src=url;
 if(old)URL.revokeObjectURL(old);
}
function stopPolling(id){
 const s=sessions.get(id);if(s?.timer)clearInterval(s.timer);
 const old=objectUrls.get(id);if(old){URL.revokeObjectURL(old);objectUrls.delete(id);}
}
function deviceTile(d){
 const card=document.createElement('article');card.className='tv-device';card.dataset.device=d.id;
 const title=document.createElement('h2');title.textContent=d.displayName;
 const status=document.createElement('div');status.className='tv-status';status.textContent=d.online?'Online':'Offline';
 const img=document.createElement('img');img.className='tv-screen';img.alt='Approved shared screen from '+d.displayName;img.dataset.frame=d.id;img.hidden=true;
 const actions=document.createElement('div');actions.className='tv-actions';
 const request=document.createElement('button');request.type='button';request.textContent='Request screen view';request.disabled=!d.online||sessions.has(d.id);
 request.addEventListener('click',()=>requestView(d,status,img,request));
 const stop=document.createElement('button');stop.type='button';stop.className='secondary';stop.textContent='Stop viewing';stop.hidden=true;
 stop.addEventListener('click',()=>stopView(d.id,status,img,request,stop));
 const controlRequest=document.createElement('button');controlRequest.type='button';controlRequest.className='secondary';controlRequest.textContent='Request TV control';controlRequest.disabled=!d.online||controlSessions.has(d.id);
 controlRequest.addEventListener('click',()=>requestControl(d,status,controlRequest,panel));
 actions.append(request,stop,controlRequest);
 const panel=document.createElement('section');panel.className='tv-control-panel';panel.hidden=true;
 card.append(title,status,img,actions,panel);
 const existing=controlSessions.get(d.id);
 if(existing){
  controlRequest.disabled=true;
  panel.hidden=existing.status!=='Active';
  if(existing.status==='Active')buildControlPanel(d.id,panel,status);
  else status.textContent='Waiting for TV owner to approve remote control…';
 }
 return card;
}
function buildControlPanel(deviceId,panel,status){
 panel.replaceChildren();
 const heading=document.createElement('h3');heading.textContent='TV touchpad';
 const hint=document.createElement('p');hint.className='tv-control-hint';hint.textContent='Click to tap. Drag to swipe. The TV owner can stop this session at any time.';
 const pad=document.createElement('div');pad.className='tv-touchpad';pad.setAttribute('role','application');pad.setAttribute('aria-label','TV remote touchpad');
 let origin=null;
 const point=(event)=>{const r=pad.getBoundingClientRect();return{x:Math.max(0,Math.min(1000,Math.round((event.clientX-r.left)/r.width*1000))),y:Math.max(0,Math.min(1000,Math.round((event.clientY-r.top)/r.height*1000)))};};
 pad.addEventListener('pointerdown',event=>{if(event.button!==0)return;origin={...point(event),time:Date.now()};pad.setPointerCapture(event.pointerId);});
 pad.addEventListener('pointerup',event=>{
  if(!origin)return;const finish=point(event);const begin=origin;origin=null;
  const distance=Math.hypot(finish.x-begin.x,finish.y-begin.y);
  if(distance<35)sendControlCommand(deviceId,{action:'tap',x:begin.x,y:begin.y});
  else sendControlCommand(deviceId,{action:'swipe',x:begin.x,y:begin.y,endX:finish.x,endY:finish.y,durationMs:Math.max(120,Math.min(1500,Date.now()-begin.time))});
 });
 pad.addEventListener('pointercancel',()=>{origin=null;});
 const buttons=document.createElement('div');buttons.className='tv-control-buttons';
 const back=document.createElement('button');back.type='button';back.textContent='Back';back.addEventListener('click',()=>sendControlCommand(deviceId,{action:'back'}));
 const home=document.createElement('button');home.type='button';home.textContent='Home';home.className='secondary';home.addEventListener('click',()=>sendControlCommand(deviceId,{action:'home'}));
 buttons.append(back,home);
 const entry=document.createElement('input');entry.type='text';entry.maxLength=500;entry.placeholder='Type into the focused TV field';entry.setAttribute('aria-label','Text to send to TV');
 const send=document.createElement('button');send.type='button';send.textContent='Send text';send.addEventListener('click',()=>{if(entry.value)sendControlCommand(deviceId,{action:'text',text:entry.value});});
 const stop=document.createElement('button');stop.type='button';stop.className='secondary';stop.textContent='Stop remote control';stop.addEventListener('click',()=>stopControl(deviceId,status,panel));
 const hintStatus=document.createElement('p');hintStatus.className='tv-control-hint';hintStatus.textContent='Commands are sent only during this approved, temporary session.';
 panel.append(heading,hint,pad,buttons,entry,send,stop,hintStatus);
}
async function requestControl(d,status,button,panel){
 button.disabled=true;status.textContent='Requesting TV control approval…';
 try{
  const r=await api('/api/tv-control/sessions',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({deviceId:d.id})});
  const data=await r.json().catch(()=>({}));if(!r.ok)throw new Error(data.error||'Could not request TV control ('+r.status+').');
  const session={id:data.id,status:'Pending',timer:null};controlSessions.set(d.id,session);
  status.textContent='Waiting for someone at the TV to approve…';
  session.timer=setInterval(()=>pollControlSession(d.id,status,button,panel),1000);
  await pollControlSession(d.id,status,button,panel);
 }catch(e){status.textContent=e.message;button.disabled=false;}
}
async function pollControlSession(deviceId,status,button,panel){
 const session=controlSessions.get(deviceId);if(!session)return;
 try{
  const r=await api('/api/tv-control/sessions/'+encodeURIComponent(session.id));
  if(!r.ok)throw new Error('TV control session is unavailable.');
  const data=await r.json();session.status=data.status;
  if(data.status==='Pending'){status.textContent='Waiting for TV owner approval…';return;}
  if(data.status==='Active'){
   status.textContent='REMOTE CONTROL ACTIVE · TV owner approved';
   if(panel.hidden){panel.hidden=false;buildControlPanel(deviceId,panel,status);}
   return;
  }
  status.textContent='TV control '+String(data.status).toLowerCase()+'.';
  clearInterval(session.timer);controlSessions.delete(deviceId);panel.hidden=true;button.disabled=false;
 }catch(e){
  status.textContent=e.message;clearInterval(session.timer);controlSessions.delete(deviceId);panel.hidden=true;button.disabled=false;
 }
}
async function sendControlCommand(deviceId,command){
 const session=controlSessions.get(deviceId);if(!session||session.status!=='Active')return;
 try{
  const r=await api('/api/tv-control/sessions/'+encodeURIComponent(session.id)+'/commands',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({...command,x:command.x??0,y:command.y??0,endX:command.endX??0,endY:command.endY??0,durationMs:command.durationMs??0,text:command.text??null})});
  if(!r.ok){const data=await r.json().catch(()=>({}));message.textContent=data.error||'TV command could not be sent.';}
 }catch{message.textContent='Could not reach the WorkWatch server.';}
}
async function stopControl(deviceId,status,panel){
 const session=controlSessions.get(deviceId);if(!session)return;
 clearInterval(session.timer);
 try{await api('/api/tv-control/sessions/'+encodeURIComponent(session.id)+'/stop',{method:'POST'});}catch{}
 controlSessions.delete(deviceId);panel.hidden=true;
 const button=panel.parentElement.querySelectorAll('.tv-actions button')[2];if(button)button.disabled=false;
 status.textContent='TV remote control stopped.';
}
async function loadDevices(){
 if(!csrf)return;
 try{
  const r=await api('/api/devices');if(!r.ok)throw new Error('Device list unavailable ('+r.status+').');
  const devices=await r.json();
  // A device that misses heartbeats must not leave a stale live-view or
  // remote-control panel active in the administrator's browser.
  for(const d of devices){
   if(d.online)continue;
   const view=sessions.get(d.id);
   if(view){
    if(view.timer)clearInterval(view.timer);
    sessions.delete(d.id);
    stopPolling(d.id);
    void api('/api/screen-share/sessions/'+encodeURIComponent(view.id)+'/stop',{method:'POST'}).catch(()=>{});
   }
   const control=controlSessions.get(d.id);
   if(control){
    if(control.timer)clearInterval(control.timer);
    controlSessions.delete(d.id);
    void api('/api/tv-control/sessions/'+encodeURIComponent(control.id)+'/stop',{method:'POST'}).catch(()=>{});
   }
  }
  for(const s of sessions.values()){if(s.timer)clearInterval(s.timer);s.timer=null;}
  for(const s of controlSessions.values()){if(s.timer)clearInterval(s.timer);s.timer=null;}
  grid.replaceChildren();
  if(!devices.length){grid.innerHTML='<div class="tv-empty">No registered devices yet.</div>';return;}
  devices.forEach(d=>grid.append(deviceTile(d)));
  for(const [id,s] of controlSessions){
   const card=grid.querySelector('[data-device="'+CSS.escape(id)+'"]');
   if(!card)continue;
   const status=card.querySelector('.tv-status'),panel=card.querySelector('.tv-control-panel'),button=card.querySelectorAll('.tv-actions button')[2];
   button.disabled=true;
   if(s.status==='Active'){panel.hidden=false;status.textContent='REMOTE CONTROL ACTIVE · TV owner approved';buildControlPanel(id,panel,status);}
   else status.textContent='Waiting for TV owner approval…';
   s.timer=setInterval(()=>pollControlSession(id,status,button,panel),1000);
  }
  for(const [id,s] of sessions){
   const card=grid.querySelector('[data-device="'+CSS.escape(id)+'"]');
   if(!card){continue;}
   const status=card.querySelector('.tv-status'),img=card.querySelector('img'),buttons=card.querySelectorAll('button');
   buttons[0].disabled=true;buttons[1].hidden=false;
   status.textContent=s.status==='Pending'?'Waiting for employee approval…':'LIVE · Approved · Not recording';
   if(s.status==='Active'){img.hidden=false;const saved=objectUrls.get(id);if(saved)img.src=saved;}
   s.timer=setInterval(()=>pollSession(id,status,img,buttons[0],buttons[1]),1200);
  }
  message.textContent=devices.length+' registered device(s) · '+devices.filter(x=>x.online).length+' online';
 }catch(e){message.textContent=e.message;}
}
async function requestView(d,status,img,request){
 request.disabled=true;status.textContent='Sending request…';
 try{
  const r=await api('/api/screen-share/sessions',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({deviceId:d.id})});
  const data=await r.json().catch(()=>({}));if(!r.ok)throw new Error(data.error||'Request failed ('+r.status+').');
  const session={id:data.id,status:'Pending',timer:null};sessions.set(d.id,session);
  const card=request.closest('.tv-device');const stop=card.querySelectorAll('button')[1];stop.hidden=false;
  status.textContent='Waiting for employee approval…';
  session.timer=setInterval(()=>pollSession(d.id,status,img,request,stop),1200);
  await pollSession(d.id,status,img,request,stop);
 }catch(e){status.textContent=e.message;request.disabled=false;}
}
async function pollSession(deviceId,status,img,request,stop){
 const s=sessions.get(deviceId);if(!s)return;
 try{
  const r=await api('/api/screen-share/sessions/'+encodeURIComponent(s.id));
  if(!r.ok)throw new Error('Session ended or unavailable.');
  const data=await r.json();s.status=data.status;
  if(data.status==='Pending'){status.textContent='Waiting for employee approval…';return;}
  if(data.status==='Active'){
   status.textContent='LIVE · '+safe(data.deviceName)+' · Approved · Not recording';img.hidden=false;
   const fr=await fetch('/api/screen-share/sessions/'+encodeURIComponent(s.id)+'/frame',{credentials:'same-origin',cache:'no-store'});
   if(fr.ok&&fr.status!==204)setImage(deviceId,await fr.blob());
   return;
  }
  status.textContent='Session '+String(data.status).toLowerCase()+'.';
  stopPolling(deviceId);sessions.delete(deviceId);img.hidden=true;request.disabled=false;stop.hidden=true;
 }catch(e){status.textContent=e.message;stopPolling(deviceId);sessions.delete(deviceId);img.hidden=true;request.disabled=false;stop.hidden=true;}
}
function safe(v){return String(v??'');}
async function stopView(deviceId,status,img,request,stop){
 const s=sessions.get(deviceId);if(!s)return;
 try{await api('/api/screen-share/sessions/'+encodeURIComponent(s.id)+'/stop',{method:'POST'});}catch{}
 stopPolling(deviceId);sessions.delete(deviceId);img.hidden=true;img.removeAttribute('src');status.textContent='Viewing stopped.';request.disabled=false;stop.hidden=true;
}
checkSession();
