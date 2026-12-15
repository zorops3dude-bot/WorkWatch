let csrf='';
let refreshTimer=null;
const sessions=new Map();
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
 for(const id of sessions.keys())stopPolling(id);
 sessions.clear();csrf='';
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
 for(const [deviceId,s] of sessions){try{await api('/api/screen-share/sessions/'+encodeURIComponent(s.id)+'/stop',{method:'POST'});}catch{}stopPolling(deviceId);}
 sessions.clear();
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
 actions.append(request,stop);card.append(title,status,img,actions);
 return card;
}
async function loadDevices(){
 if(!csrf)return;
 try{
  const r=await api('/api/devices');if(!r.ok)throw new Error('Device list unavailable ('+r.status+').');
  const devices=await r.json();
  for(const s of sessions.values()){if(s.timer)clearInterval(s.timer);s.timer=null;}
  grid.replaceChildren();
  if(!devices.length){grid.innerHTML='<div class="tv-empty">No registered devices yet.</div>';return;}
  devices.forEach(d=>grid.append(deviceTile(d)));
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
