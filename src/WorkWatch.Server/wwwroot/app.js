const authPanel=document.getElementById('authPanel');
const authMessage=document.getElementById('authMessage');
const dashboardContent=document.getElementById('dashboardContent');
const message=document.getElementById('message');
const onlineTiles=document.getElementById('onlineTiles');
const offlineList=document.getElementById('offlineList');
let csrfToken='';
let currentRole='';
let screenShareSessionId='';
let screenShareStatusTimer=null;
let screenShareFrameUrl='';
let refreshTimer=null;
let inactivityTimer=null;
const inactivityLimitMs=15*60*1000;
const previousOnline=new Map();
const recentlyDisconnectedUntil=new Map();

function safeText(value){return String(value??'');}
function setAuthMessage(text){authMessage.textContent=text;}
function clearScreenShareImage(){
 const image=document.getElementById('screenShareImage');
 image.hidden=true;image.removeAttribute('src');
 if(screenShareFrameUrl){URL.revokeObjectURL(screenShareFrameUrl);screenShareFrameUrl='';}
}
function stopScreenSharePolling(){
 if(screenShareStatusTimer){clearInterval(screenShareStatusTimer);screenShareStatusTimer=null;}
 clearScreenShareImage();
 screenShareSessionId='';
 document.getElementById('stopScreenShare').hidden=true;
 document.getElementById('screenSharePanel').hidden=true;
}
function stopDashboardTimers(){
 stopScreenSharePolling();
 if(refreshTimer){clearInterval(refreshTimer);refreshTimer=null;}
 if(inactivityTimer){clearTimeout(inactivityTimer);inactivityTimer=null;}
}
function resetInactivityTimer(){
 if(!csrfToken)return;
 if(inactivityTimer)clearTimeout(inactivityTimer);
 inactivityTimer=setTimeout(()=>signOut(true),inactivityLimitMs);
}
document.addEventListener('pointerdown',resetInactivityTimer);
document.addEventListener('keydown',resetInactivityTimer);
document.addEventListener('input',resetInactivityTimer);

async function adminFetch(url,options={}){
 const method=(options.method||'GET').toUpperCase();
 const headers=new Headers(options.headers||{});
 if(method!=='GET'&&method!=='HEAD')headers.set('X-WorkWatch-CSRF',csrfToken);
 const response=await fetch(url,{...options,method,headers,credentials:'same-origin',cache:'no-store'});
 if(response.status===401){await showSignedOut('Your administrator session has expired. Please sign in again.');}
 return response;
}
function showAuthForms(setupRequired){
 authPanel.hidden=false;
 dashboardContent.hidden=true;
 document.getElementById('lock').hidden=true;
 document.getElementById('refresh').hidden=true;
 document.getElementById('setupForm').hidden=!setupRequired;
 document.getElementById('loginForm').hidden=setupRequired;
}
function showDashboard(user){
 currentRole=user.role||'';
 authPanel.hidden=true;
 dashboardContent.hidden=false;
 document.getElementById('lock').hidden=false;
 document.getElementById('refresh').hidden=false;
 document.getElementById('tvConnectPanel').hidden=currentRole!=='Administrator';
 message.textContent='Signed in as '+safeText(user.username)+' · '+safeText(user.role);
 resetInactivityTimer();
 if(refreshTimer)clearInterval(refreshTimer);
 loadDevices();
 refreshTimer=setInterval(loadDevices,15000);
}
async function showSignedOut(reason){
 stopDashboardTimers();
 csrfToken='';
 previousOnline.clear();
 recentlyDisconnectedUntil.clear();
 dashboardContent.hidden=true;
 document.getElementById('total').textContent='—';
 document.getElementById('online').textContent='—';
 document.getElementById('offline').textContent='—';
 onlineTiles.replaceChildren();
 offlineList.replaceChildren();
 document.getElementById('auditList').replaceChildren();
 document.getElementById('historyList').textContent='Revoked device history is hidden.';
 document.getElementById('registrationResult').replaceChildren();
 document.getElementById('setupSecret').value='';
 document.getElementById('setupPassword').value='';
 document.getElementById('loginPassword').value='';
 document.getElementById('lock').hidden=true;
 document.getElementById('refresh').hidden=true;
 try{
  const status=await fetch('/api/auth/status',{credentials:'same-origin',cache:'no-store'});
  const data=await status.json();
  showAuthForms(!!data.setupRequired);
 }catch{
  showAuthForms(false);
 }
 setAuthMessage(reason||'Sign in to continue.');
}
async function checkSession(){
 try{
  const response=await fetch('/api/auth/session',{credentials:'same-origin',cache:'no-store'});
  if(response.ok){
   const user=await response.json();
   csrfToken=user.csrfToken||'';
   if(!csrfToken)throw new Error('The server did not provide a CSRF token.');
   showDashboard(user);
   return;
  }
  await showSignedOut('Sign in to access the dashboard.');
 }catch(error){
  await showSignedOut('Could not check the administrator session: '+error.message);
 }
}
async function authenticate(endpoint,payload){
 setAuthMessage('Please wait…');
 try{
  const response=await fetch(endpoint,{
   method:'POST',
   headers:{'Content-Type':'application/json'},
   credentials:'same-origin',
   cache:'no-store',
   body:JSON.stringify(payload)
  });
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(data.error||'Sign-in failed. Check the details and try again.');
  csrfToken=data.csrfToken||'';
  if(!csrfToken)throw new Error('The server did not return a session protection token.');
  document.getElementById('setupSecret').value='';
  document.getElementById('setupPassword').value='';
  document.getElementById('loginPassword').value='';
  showDashboard(data);
 }catch(error){setAuthMessage(error.message);}
}
document.getElementById('createAdmin').addEventListener('click',()=>{
 const setupSecret=document.getElementById('setupSecret').value.trim();
 const username=document.getElementById('setupUsername').value.trim();
 const password=document.getElementById('setupPassword').value;
 if(!setupSecret||!username||password.length<12){setAuthMessage('Enter the setup secret, a username, and a password of at least 12 characters.');return;}
 authenticate('/api/auth/setup',{setupSecret,username,password});
});
document.getElementById('login').addEventListener('click',()=>{
 const username=document.getElementById('loginUsername').value.trim();
 const password=document.getElementById('loginPassword').value;
 if(!username||!password){setAuthMessage('Enter your username and password.');return;}
 authenticate('/api/auth/login',{username,password});
});
document.getElementById('loginPassword').addEventListener('keydown',event=>{if(event.key==='Enter')document.getElementById('login').click();});
document.getElementById('setupPassword').addEventListener('keydown',event=>{if(event.key==='Enter')document.getElementById('createAdmin').click();});

async function signOut(automatic=false){
 const token=csrfToken;
 if(token&&screenShareSessionId){
  try{await fetch('/api/screen-share/sessions/'+encodeURIComponent(screenShareSessionId)+'/stop',{method:'POST',headers:{'X-WorkWatch-CSRF':token},credentials:'same-origin',cache:'no-store'});}catch{}
 }
 stopDashboardTimers();
 try{
  if(token){
   await fetch('/api/auth/logout',{
    method:'POST',
    headers:{'X-WorkWatch-CSRF':token},
    credentials:'same-origin',
    cache:'no-store'
   });
  }
 }catch{}
 await showSignedOut(automatic?'Dashboard automatically locked after 15 minutes of inactivity.':'You have signed out.');
}
document.getElementById('sendTvFile').addEventListener('click',async()=>{
 const target=document.getElementById('tvTransferTarget').value;
 const file=document.getElementById('tvTransferFile').files[0];
 const status=document.getElementById('tvTransferStatus');
 const button=document.getElementById('sendTvFile');
 if(!target){status.textContent='Pair a TV first.';return;}
 if(!file){status.textContent='Choose a file first.';return;}
 if(file.size<=0||file.size>100*1024*1024){status.textContent='Choose a file between 1 byte and 100 MB.';return;}
 const form=new FormData();form.append('file',file,file.name);
 button.disabled=true;status.textContent='Uploading '+file.name+'…';
 try{
  const response=await adminFetch('/api/tv-connect/transfers/'+encodeURIComponent(target),{method:'POST',body:form});
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(data.error||'Upload failed ('+response.status+').');
  status.textContent='Queued '+data.fileName+' ('+Math.ceil(data.sizeBytes/1024)+' KB) for the TV. The TV receiver is still being developed.';
  document.getElementById('tvTransferFile').value='';
 }catch(error){status.textContent=error.message;}
 finally{button.disabled=false;}
});
document.getElementById('createTvPairingCode').addEventListener('click',async()=>{
 const output=document.getElementById('tvPairingResult');
 const button=document.getElementById('createTvPairingCode');
 button.disabled=true;output.textContent='Generating a one-time code…';
 try{
  const response=await adminFetch('/api/tv-connect/pairing-codes',{method:'POST'});
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(data.error||'Could not create a pairing code ('+response.status+').');
  output.replaceChildren();
  const label=document.createElement('p');label.textContent='Enter this code in WorkWatch TV Connect on your TV:';
  const code=document.createElement('strong');code.className='tv-pairing-code';code.textContent=data.code;
  const expiry=document.createElement('p');expiry.textContent='Expires: '+new Date(data.expiresUtc).toLocaleTimeString();
  output.append(label,code,expiry);
 }catch(error){output.textContent=error.message;}
 finally{button.disabled=false;}
});
document.getElementById('lock').addEventListener('click',()=>signOut(false));


async function loadAdminAccounts(){
 const list=document.getElementById('adminAccountList');
 try{
  const response=await adminFetch('/api/admin-users');
  if(!response.ok)throw new Error('Account list request failed ('+response.status+').');
  const accounts=await response.json();list.replaceChildren();
  if(!accounts.length){list.textContent='No accounts found.';return;}
  accounts.forEach(account=>{
   const item=document.createElement('div');item.className='offline-item';
   const title=document.createElement('strong');title.textContent=account.username+' · '+account.role;
   const detail=document.createElement('div');detail.className='muted compact-gap';
   detail.textContent=(account.isDisabled?'Disabled':'Active')+' · Created '+new Date(account.createdUtc).toLocaleString();
   item.append(title,detail);
   if(!account.isDisabled){
    const disable=document.createElement('button');disable.type='button';disable.className='secondary revoke-button';disable.textContent='Disable account';
    disable.addEventListener('click',async()=>{
     if(!confirm('Disable '+account.username+'? Their existing sessions will be revoked.'))return;
     try{
      const result=await adminFetch('/api/admin-users/'+encodeURIComponent(account.id),{method:'DELETE'});
      const data=await result.json().catch(()=>({}));
      if(!result.ok)throw new Error(data.error||'Disable failed ('+result.status+').');
      document.getElementById('adminAccountMessage').textContent='Account disabled. '+data.revokedSessions+' session(s) revoked.';
      await loadAdminAccounts();
     }catch(error){document.getElementById('adminAccountMessage').textContent=error.message;}
    });
    item.append(disable);
   }
   list.append(item);
  });
 }catch(error){list.textContent=error.message;}
}
document.getElementById('createAdminAccount').addEventListener('click',async()=>{
 const username=document.getElementById('newAdminUsername').value.trim();
 const password=document.getElementById('newAdminPassword').value;
 const role=document.getElementById('newAdminRole').value;
 const status=document.getElementById('adminAccountMessage');
 if(username.length<3||password.length<12){status.textContent='Enter a username of at least 3 characters and a password of at least 12 characters.';return;}
 status.textContent='Creating account…';
 try{
  const response=await adminFetch('/api/admin-users',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({username,password,role})});
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(data.error||'Account creation failed ('+response.status+').');
  document.getElementById('newAdminUsername').value='';
  document.getElementById('newAdminPassword').value='';
  status.textContent='Created '+data.username+' as '+data.role+'. Give the password to the account owner through a secure channel.';
  await loadAdminAccounts();
 }catch(error){status.textContent=error.message;}
});

function screenShareButton(device){
 const button=document.createElement('button');
 button.type='button';button.className='secondary screen-share-button';
 button.textContent='Request screen view';
 button.addEventListener('click',event=>{event.stopPropagation();startScreenShare(device);});
 return button;
}
async function startScreenShare(device){
 if(currentRole!=='Administrator')return;
 const status=document.getElementById('screenShareStatus');
 document.getElementById('screenSharePanel').hidden=false;
 status.textContent='Sending a screen-view request to '+safeText(device.displayName)+'…';
 clearScreenShareImage();
 document.getElementById('stopScreenShare').hidden=false;
 try{
  const response=await adminFetch('/api/screen-share/sessions',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({deviceId:device.id})});
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(data.error||'Could not request screen view ('+response.status+').');
  screenShareSessionId=data.id;
  status.textContent='Request sent. Waiting for the laptop user to approve…';
  if(screenShareStatusTimer)clearInterval(screenShareStatusTimer);
  screenShareStatusTimer=setInterval(pollScreenShareSession,1500);
  await pollScreenShareSession();
 }catch(error){status.textContent=error.message;}
}
async function pollScreenShareSession(){
 if(!screenShareSessionId)return;
 const status=document.getElementById('screenShareStatus');
 try{
  const response=await adminFetch('/api/screen-share/sessions/'+encodeURIComponent(screenShareSessionId));
  if(!response.ok)throw new Error('Session status unavailable ('+response.status+').');
  const session=await response.json();
  if(session.status==='Pending'){
   status.textContent='Waiting for '+safeText(session.deviceName)+' to approve the request…';
   return;
  }
  if(session.status==='Active'){
   status.textContent='Connected to '+safeText(session.deviceName)+' · View-only · Not recording';
   await loadScreenShareFrame();
   return;
  }
  status.textContent='Screen-sharing session '+safeText(session.status.toLowerCase())+'.';
  if(screenShareStatusTimer){clearInterval(screenShareStatusTimer);screenShareStatusTimer=null;}
  clearScreenShareImage();
  document.getElementById('stopScreenShare').hidden=true;
 }catch(error){
  status.textContent=error.message;
  if(screenShareStatusTimer){clearInterval(screenShareStatusTimer);screenShareStatusTimer=null;}
 }
}
async function loadScreenShareFrame(){
 if(!screenShareSessionId)return;
 try{
  const response=await fetch('/api/screen-share/sessions/'+encodeURIComponent(screenShareSessionId)+'/frame',{credentials:'same-origin',cache:'no-store'});
  if(response.status===204||!response.ok)return;
  const blob=await response.blob();
  const url=URL.createObjectURL(blob);
  const image=document.getElementById('screenShareImage');
  const previous=screenShareFrameUrl;
  screenShareFrameUrl=url;
  image.src=url;image.hidden=false;
  if(previous)URL.revokeObjectURL(previous);
 }catch{}
}
document.getElementById('stopScreenShare').addEventListener('click',async()=>{
 if(!screenShareSessionId)return;
 const id=screenShareSessionId;
 try{await adminFetch('/api/screen-share/sessions/'+encodeURIComponent(id)+'/stop',{method:'POST'});}catch{}
 document.getElementById('screenShareStatus').textContent='You stopped the screen-sharing session.';
 if(screenShareStatusTimer){clearInterval(screenShareStatusTimer);screenShareStatusTimer=null;}
 document.getElementById('screenShareImage').hidden=true;
});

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
 details.append(id,created);card.append(title,status,last,details,rotateButton(device),revokeButton(device));if(currentRole==='Administrator')card.append(screenShareButton(device));return card;
}
function offlineCard(device){
 const item=document.createElement('div');item.className='offline-item';
 const title=document.createElement('strong');title.textContent=safeText(device.displayName);
 const last=document.createElement('div');last.className='muted compact-gap';
 last.textContent='Last seen: '+(device.lastSeenUtc?new Date(device.lastSeenUtc).toLocaleString():'Never');
 item.append(title,last,rotateButton(device),revokeButton(device));
 if(recentlyDisconnectedUntil.has(device.id)){const recent=document.createElement('div');recent.className='recent-label';recent.textContent='Recently disconnected';item.append(recent);}
 return item;
}
async function rotateDevice(device){
 if(!confirm('Rotate the token for '+safeText(device.displayName)+'? Its current client will disconnect until updated with the new token.'))return;
 try{
  const response=await adminFetch('/api/devices/'+encodeURIComponent(device.id)+'/rotate-token',{method:'POST'});
  if(!response.ok)throw new Error('Token rotation failed ('+response.status+').');
  const data=await response.json();
  const result=document.getElementById('registrationResult');result.replaceChildren();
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
 const button=document.createElement('button');button.type='button';button.className='secondary revoke-button';button.textContent='Rotate token';
 button.addEventListener('click',event=>{event.stopPropagation();rotateDevice(device);});return button;
}
async function revokeDevice(device){
 if(!confirm('Revoke '+safeText(device.displayName)+'? Its saved client token will stop working.'))return;
 try{
  const response=await adminFetch('/api/devices/'+encodeURIComponent(device.id),{method:'DELETE'});
  if(!response.ok)throw new Error(response.status===404?'Device no longer exists.':'Revocation failed ('+response.status+').');
  message.textContent='Device revoked. Its client token can no longer check in.';
  await loadDevices();
 }catch(error){message.textContent=error.message;}
}
function revokeButton(device){
 const button=document.createElement('button');button.type='button';button.className='secondary revoke-button';button.textContent='Revoke device';
 button.addEventListener('click',event=>{event.stopPropagation();revokeDevice(device);});return button;
}
async function loadAudit(){
 const list=document.getElementById('auditList');
 try{
  const response=await adminFetch('/api/audit');
  if(!response.ok)throw new Error('Audit request failed ('+response.status+')');
  const events=await response.json();list.replaceChildren();
  if(!events.length){list.textContent='No audit events recorded yet.';return;}
  events.forEach(event=>{
   const item=document.createElement('div');item.className='offline-item';
   const title=document.createElement('strong');title.textContent=safeText(event.eventType).replaceAll('_',' ');
   const detail=document.createElement('div');detail.className='muted compact-gap';
   detail.textContent=new Date(event.occurredUtc).toLocaleString()+' · '+safeText(event.sourceIp)+(event.targetDeviceId?' · Device '+safeText(event.targetDeviceId):'');
   item.append(title,detail);list.append(item);
  });
 }catch(error){list.textContent=error.message;}
}
async function loadDevices(){
 try{
  const response=await adminFetch('/api/devices');
  if(!response.ok)throw new Error('Device request failed ('+response.status+').');
  const devices=await response.json();const now=Date.now();
  devices.forEach(device=>{
   const wasOnline=previousOnline.get(device.id);
   if(wasOnline===true&&!device.online)recentlyDisconnectedUntil.set(device.id,now+5*60*1000);
   previousOnline.set(device.id,!!device.online);
  });
  for(const [id,until] of recentlyDisconnectedUntil){if(until<=now)recentlyDisconnectedUntil.delete(id);}
  const tvSelect=document.getElementById('tvTransferTarget');
   const previousTv=tvSelect.value;
   tvSelect.replaceChildren();
   const tvDevices=devices.filter(d=>/tv|ematic|agt419/i.test(d.displayName||''));
   if(!tvDevices.length){
    const option=document.createElement('option');option.value='';option.textContent='No paired TV found';tvSelect.append(option);
   }else{
    tvDevices.forEach(device=>{const option=document.createElement('option');option.value=device.id;option.textContent=device.displayName+(device.online?' · Online':' · Offline');tvSelect.append(option);});
    if(tvDevices.some(d=>d.id===previousTv))tvSelect.value=previousTv;
   }
   const online=devices.filter(d=>d.online),offline=devices.filter(d=>!d.online);
  document.getElementById('total').textContent=devices.length;
  document.getElementById('online').textContent=online.length;
  document.getElementById('offline').textContent=offline.length;
  onlineTiles.replaceChildren();offlineList.replaceChildren();
  if(online.length)online.forEach(d=>onlineTiles.append(deviceCard(d)));else onlineTiles.textContent='No devices are currently online.';
  if(offline.length)offline.forEach(d=>{
   const item=offlineCard(d);
   if(recentlyDisconnectedUntil.has(d.id)){item.classList.add('recently-disconnected');item.title='Recently disconnected';}
   offlineList.append(item);
  });else offlineList.textContent='No offline devices.';
  message.textContent='Updated at '+new Date().toLocaleTimeString();
  await loadAudit();
 }catch(error){message.textContent='Could not load devices: '+error.message;}
}
document.getElementById('history').addEventListener('click',async()=>{
 const list=document.getElementById('historyList');const button=document.getElementById('history');
 if(button.dataset.visible==='true'){button.dataset.visible='false';button.textContent='Show revoked devices';list.textContent='Revoked device history is hidden.';return;}
 try{
  const response=await adminFetch('/api/devices/history');
  if(!response.ok)throw new Error('History request failed ('+response.status+').');
  const devices=await response.json();list.replaceChildren();
  if(!devices.length)list.textContent='No revoked devices.';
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
document.getElementById('refresh').addEventListener('click',loadDevices);
document.getElementById('register').addEventListener('click',async()=>{
 const name=document.getElementById('deviceName').value.trim();const result=document.getElementById('registrationResult');
 if(!name){result.textContent='Enter a device display name.';return;}
 result.textContent='Registering…';
 try{
  const response=await adminFetch('/api/devices',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({displayName:name})});
  const data=await response.json().catch(()=>({}));
  if(!response.ok)throw new Error(data.error||'Registration failed ('+response.status+').');
  result.replaceChildren();
  const notice=document.createElement('p');notice.textContent='Device registered. Save this token now; it will not be shown again:';
  const token=document.createElement('textarea');token.readOnly=true;token.rows=3;token.className='token-output';token.value=data.deviceToken;
  const copy=document.createElement('button');copy.type='button';copy.textContent='Copy device token';copy.className='token-copy';
  copy.addEventListener('click',async()=>{try{await navigator.clipboard.writeText(data.deviceToken);copy.textContent='Copied';}catch{token.focus();token.select();copy.textContent='Select and copy the token';}});
  result.append(notice,token,copy);document.getElementById('deviceName').value='';
  await loadDevices();
 }catch(error){result.textContent='Could not register device: '+error.message;}
});
checkSession();
