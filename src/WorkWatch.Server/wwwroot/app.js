const keyInput=document.getElementById('adminKey');
const message=document.getElementById('message');
const onlineTiles=document.getElementById('onlineTiles');
const offlineList=document.getElementById('offlineList');
let timer=null;
let inactivityTimer=null;
const inactivityLimitMs=15*60*1000;
function resetInactivityTimer(){
 if(inactivityTimer)clearTimeout(inactivityTimer);
 inactivityTimer=setTimeout(()=>{
  document.getElementById('lock').click();
  message.textContent='Dashboard automatically locked after 15 minutes of inactivity.';
 },inactivityLimitMs);
}
document.addEventListener('pointerdown',resetInactivityTimer);
document.addEventListener('keydown',resetInactivityTimer);
document.addEventListener('input',resetInactivityTimer);
resetInactivityTimer();
const previousOnline=new Map();
const recentlyDisconnectedUntil=new Map();
function safeText(value){return String(value??'');}
function deviceCard(device){
 const card=document.createElement('article');card.className='tile';card.tabIndex=0;card.setAttribute('role','button');card.setAttribute('aria-label','Expand device '+safeText(device.displayName));
 card.addEventListener('click',()=>{card.classList.toggle('expanded');card.setAttribute('aria-expanded',card.classList.contains('expanded')?'true':'false');});
 card.addEventListener('keydown',e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();card.click();}});
 
 const title=document.createElement('h3');title.textContent=safeText(device.displayName);
 const status=document.createElement('span');status.className='status';status.innerHTML='<span class="dot"></span> Online';
 const last=document.createElement('p');last.textContent='Last check-in: '+(device.lastSeenUtc?new Date(device.lastSeenUtc).toLocaleString():'Not yet received');
 const details=document.createElement('div');details.className='tile-details';
 const id=document.createElement('p');id.textContent='Device ID: '+safeText(device.id);
 const created=document.createElement('p');created.textContent='Registered: '+(device.createdUtc?new Date(device.createdUtc).toLocaleString():'Unknown');
 details.append(id,created);card.append(title,status,last,details,rotateButton(device),revokeButton(device));return card;
}
function offlineCard(device){
 const item=document.createElement('div');item.className='offline-item';
 const title=document.createElement('strong');title.textContent=safeText(device.displayName);
 const last=document.createElement('div');last.className='muted';last.className='muted compact-gap';
 last.textContent='Last seen: '+(device.lastSeenUtc?new Date(device.lastSeenUtc).toLocaleString():'Never');
 item.append(title,last,rotateButton(device),revokeButton(device));
 if(recentlyDisconnectedUntil.has(device.id)){const recent=document.createElement('div');recent.className='recent-label';recent.textContent='Recently disconnected';item.append(recent);}
 return item;
}

async function rotateDevice(device){
 const key=keyInput.value.trim();
 if(!key||!confirm('Rotate the token for '+safeText(device.displayName)+'? Its current client will disconnect until updated with the new token.'))return;
 try{
  const response=await fetch('/api/devices/'+encodeURIComponent(device.id)+'/rotate-token',{method:'POST',headers:{'X-WorkWatch-Admin-Key':key},cache:'no-store'});
  const data=await response.json();
  if(!response.ok)throw new Error(data.error||'Token rotation failed ('+response.status+').');
  const result=document.getElementById('registrationResult');
  result.replaceChildren();
  const notice=document.createElement('p');notice.textContent='New token for '+safeText(device.displayName)+'. The old token is already invalid. Copy this token into that authorised device; it is shown only once:';
  const token=document.createElement('textarea');token.readOnly=true;token.rows=3;token.className='token-output';token.value=data.deviceToken;
  const copy=document.createElement('button');copy.type='button';copy.textContent='Copy new device token';copy.className='token-copy';
  copy.addEventListener('click',async()=>{try{await navigator.clipboard.writeText(data.deviceToken);copy.textContent='Copied';}catch{token.focus();token.select();copy.textContent='Select and copy the token';}});
  result.append(notice,token,copy);
  message.textContent='Device token rotated. The device must be updated before it can check in again.';
  await loadDevices();
 }catch(error){message.textContent=error.message;}
}
function rotateButton(device){
 const button=document.createElement('button');
 button.type='button';button.className='secondary';button.textContent='Rotate token';
 button.classList.add('revoke-button');
 button.addEventListener('click',event=>{event.stopPropagation();rotateDevice(device);});
 return button;
}
async function revokeDevice(device){
 const key=keyInput.value.trim();
 if(!key||!confirm('Revoke '+safeText(device.displayName)+'? Its saved client token will stop working.'))return;
 try{
  const response=await fetch('/api/devices/'+encodeURIComponent(device.id),{method:'DELETE',headers:{'X-WorkWatch-Admin-Key':key},cache:'no-store'});
  if(!response.ok)throw new Error(response.status===404?'Device no longer exists.':'Revocation failed ('+response.status+').');
  message.textContent='Device revoked. Its client token can no longer check in.';
  await loadDevices();
 }catch(error){message.textContent=error.message;}
}
function revokeButton(device){
 const button=document.createElement('button');
 button.type='button';button.className='secondary';button.textContent='Revoke device';
 button.classList.add('revoke-button');
 button.addEventListener('click',event=>{event.stopPropagation();revokeDevice(device);});
 return button;
}
async function loadAudit(key){
 const list=document.getElementById('auditList');
 try{
  const response=await fetch('/api/audit',{headers:{'X-WorkWatch-Admin-Key':key},cache:'no-store'});
  if(!response.ok)throw new Error('Audit request failed ('+response.status+')');
  const events=await response.json();
  list.replaceChildren();
  if(!events.length){list.textContent='No audit events recorded yet.';return;}
  events.forEach(event=>{
   const item=document.createElement('div');item.className='offline-item';
   const title=document.createElement('strong');title.textContent=safeText(event.eventType).replaceAll('_',' ');
   const detail=document.createElement('div');detail.className='muted';detail.className='muted compact-gap';
   detail.textContent=new Date(event.occurredUtc).toLocaleString()+' · '+safeText(event.sourceIp)+(event.targetDeviceId?' · Device '+safeText(event.targetDeviceId):'');
   item.append(title,detail);list.append(item);
  });
 }catch(error){list.textContent=error.message;}
}
async function loadDevices(){
 const key=keyInput.value.trim();
 if(!key){message.textContent='Enter your administrator key first.';return;}
 try{
  const response=await fetch('/api/devices',{headers:{'X-WorkWatch-Admin-Key':key},cache:'no-store'});
  if(response.status===401){message.textContent='Access denied. Check the administrator key.';return;}
  if(!response.ok)throw new Error('Server error '+response.status);
  const devices=await response.json();
  const now=Date.now();
  devices.forEach(device=>{
   const wasOnline=previousOnline.get(device.id);
   if(wasOnline===true&&!device.online)recentlyDisconnectedUntil.set(device.id,now+5*60*1000);
   previousOnline.set(device.id,!!device.online);
  });
  for(const [id,until] of recentlyDisconnectedUntil){if(until<=now)recentlyDisconnectedUntil.delete(id);}
  const online=devices.filter(d=>d.online),offline=devices.filter(d=>!d.online);
  document.getElementById('total').textContent=devices.length;
  document.getElementById('online').textContent=online.length;
  document.getElementById('offline').textContent=offline.length;
  onlineTiles.replaceChildren();offlineList.replaceChildren();
  if(online.length)online.forEach(d=>onlineTiles.append(deviceCard(d)));
  else onlineTiles.textContent='No devices are currently online.';
  if(offline.length)offline.forEach(d=>{
   const item=offlineCard(d);
   if(recentlyDisconnectedUntil.has(d.id)){item.classList.add('recently-disconnected');item.title='Recently disconnected';}
   offlineList.append(item);
  });
  else offlineList.textContent='No offline devices.';
  message.textContent='Updated at '+new Date().toLocaleTimeString();
  await loadAudit(key);
 }catch(error){message.textContent='Could not load devices: '+error.message;}
}

document.getElementById('history').addEventListener('click',async()=>{
 const key=keyInput.value.trim();
 const list=document.getElementById('historyList');
 if(!key){list.textContent='Connect the dashboard first.';return;}
 const button=document.getElementById('history');
 if(button.dataset.visible==='true'){button.dataset.visible='false';button.textContent='Show revoked devices';list.textContent='Revoked device history is hidden.';return;}
 try{
  const response=await fetch('/api/devices/history',{headers:{'X-WorkWatch-Admin-Key':key},cache:'no-store'});
  if(!response.ok)throw new Error('History request failed ('+response.status+').');
  const devices=await response.json();
  list.replaceChildren();
  if(!devices.length){list.textContent='No revoked devices.';}
  devices.forEach(device=>{
   const item=document.createElement('div');item.className='offline-item';
   const title=document.createElement('strong');title.textContent=safeText(device.displayName)+' · Revoked';
   const detail=document.createElement('div');detail.className='muted compact-gap';
   detail.textContent='Device ID: '+safeText(device.id)+' · Revoked: '+(device.revokedUtc?new Date(device.revokedUtc).toLocaleString():'Unknown');
   item.append(title,detail);list.append(item);
  });
  button.dataset.visible='true';button.textContent='Hide revoked devices';
 }catch(error){list.textContent=error.message;}
});
document.getElementById('connect').addEventListener('click',()=>{
 if(timer)clearInterval(timer);
 loadDevices();timer=setInterval(loadDevices,15000);
});
document.getElementById('refresh').addEventListener('click',loadDevices);
document.getElementById('register').addEventListener('click',async()=>{
 const key=keyInput.value.trim();
 const name=document.getElementById('deviceName').value.trim();
 const result=document.getElementById('registrationResult');
 if(!key){result.textContent='Enter the administrator key first.';return;}
 if(!name){result.textContent='Enter a device display name.';return;}
 result.textContent='Registering…';
 try{
  const response=await fetch('/api/devices',{method:'POST',headers:{'Content-Type':'application/json','X-WorkWatch-Admin-Key':key},body:JSON.stringify({displayName:name}),cache:'no-store'});
  const data=await response.json();
  if(!response.ok){result.textContent=data.error||'Registration failed.';return;}
  result.replaceChildren();
  const notice=document.createElement('p');notice.textContent='Device registered. Save this token now; it will not be shown again:';
  const token=document.createElement('textarea');token.readOnly=true;token.rows=3;token.className='token-output';token.value=data.deviceToken;
  const copy=document.createElement('button');copy.type='button';copy.textContent='Copy device token';copy.className='token-copy';
  copy.addEventListener('click',async()=>{try{await navigator.clipboard.writeText(data.deviceToken);copy.textContent='Copied';}catch{token.focus();token.select();copy.textContent='Select and copy the token';}});
  result.append(notice,token,copy);
  document.getElementById('deviceName').value='';
  await loadDevices();
 }catch(error){result.textContent='Could not register device: '+error.message;}
});
document.getElementById('lock').addEventListener('click',()=>{
 if(inactivityTimer){clearTimeout(inactivityTimer);inactivityTimer=null;}
 if(timer){clearInterval(timer);timer=null;}
 keyInput.value='';
 previousOnline.clear();
 recentlyDisconnectedUntil.clear();
 document.getElementById('total').textContent='—';
 document.getElementById('online').textContent='—';
 document.getElementById('offline').textContent='—';
 onlineTiles.textContent='Dashboard locked. Enter the administrator key to reconnect.';
 offlineList.textContent='Dashboard locked.';
 document.getElementById('auditList').textContent='Dashboard locked.';
 document.getElementById('historyList').textContent='Dashboard locked.';
 const historyButton=document.getElementById('history');
 historyButton.dataset.visible='false';
 historyButton.textContent='Show revoked devices';
 document.getElementById('registrationResult').replaceChildren();
 message.textContent='Dashboard locked. The administrator key and displayed device tokens have been cleared from this page.';
});
keyInput.addEventListener('keydown',e=>{if(e.key==='Enter')document.getElementById('connect').click();});
