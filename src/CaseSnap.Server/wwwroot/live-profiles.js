async function profiles(projectId, url, op, fields) {
  const response = await fetch('/api/profiles' + (fields ? op : '?' + new URLSearchParams({projectId, url})),
    fields ? { method:'POST', headers:{'Content-Type':'application/json','X-CaseSnap':'1'},
      body:JSON.stringify({projectId, url, ...fields}) } : {cache:'no-store'});
  if (!response.ok) throw new Error((await response.json().catch(()=>({}))).error || 'This URL is not registered in the project.');
  return response.json();
}
const active = data => data.profiles.find(p=>p.id === data.activeId);

export async function loadAccount(projectId, url) {
  return active(await profiles(projectId, url))?.name || 'Choose account';
}

export async function openProfiles(projectId, url, onChanged) {
  const dialog = document.createElement('dialog');
  dialog.className = 'pf-dialog';
  dialog.setAttribute('aria-label','Login profiles');
  dialog.innerHTML = `<header class="pf-head"><h2 class="pf-title">Login profiles</h2><button class="pf-close" aria-label="Close">✕</button></header>
    <form class="pf-body" autocomplete="off">
      <label class="pf-field"><span class="pf-label">URL</span><input class="pf-input pf-mono" data-testid="profile-url" type="url" readonly></label>
      <div class="pf-field-row"><select class="pf-select" aria-label="Saved accounts" data-testid="profile-account"></select>
        <button type="button" class="pf-btn" data-testid="profile-new">＋ New</button></div>
      <div class="pf-divider"></div>
      <div class="pf-grid-2">
        <label class="pf-field"><span class="pf-label">Account name</span><input class="pf-input" data-testid="profile-name" required></label>
        <label class="pf-field"><span class="pf-label">Role <span class="pf-optional">(optional)</span></span><input class="pf-input" data-testid="profile-role"></label>
        <label class="pf-field"><span class="pf-label">Username</span><input class="pf-input" data-testid="profile-username" required></label>
        <label class="pf-field"><span class="pf-label">Password</span><input type="password" class="pf-input" data-testid="profile-password" autocomplete="new-password"></label>
      </div>
      <label class="pf-field"><span class="pf-label">Note</span><textarea class="pf-textarea" data-testid="profile-note" placeholder="What should the agent do after sign-in?"></textarea></label>
      <div role="alert" class="pf-error" hidden></div>
      <div class="pf-confirm-bar" hidden>Delete this account?
        <button type="button" class="pf-btn" data-testid="profile-keep">Cancel</button><button type="button" class="pf-btn pf-btn-danger" data-testid="profile-delete-confirm">Delete</button>
      </div>
      <div class="pf-field-row"><button type="button" class="pf-btn" data-testid="profile-delete">Delete</button>
        <button type="submit" class="pf-btn pf-btn-primary" data-testid="profile-save">Save account</button></div>
    </form>`;
  const el = key => dialog.querySelector('[data-testid="profile-'+key+'"]');
  const error = dialog.querySelector('[role=alert]');
  const confirm = dialog.querySelector('.pf-confirm-bar');
  const account = el('account');
  const keys = ['name','role','username','note'];
  let id;
  function edit(profile) {
    id = profile?.id;
    account.value = id || '';
    for (const key of keys) el(key).value = profile?.[key] || '';
    el('delete').disabled = !id;
    el('password').value = '';
    el('password').placeholder = profile?.hasPassword ? 'Leave blank to keep' : '';
    confirm.hidden = error.hidden = true;
  }
  async function sync(action, fields) {
    for (const b of dialog.querySelectorAll('form button,select')) b.disabled = true;
    try {
      const data = await profiles(projectId, url, action, fields);
      if (!dialog.open) return;
      account.replaceChildren(...data.profiles.map(p => new Option(p.name, p.id)));
      edit(active(data));
      if (fields) onChanged?.(active(data)?.name || 'Choose account');
    } catch(e) {
      error.hidden = false;
      error.textContent = e.message;
    } finally {
      for (const b of dialog.querySelectorAll('form button,select')) b.disabled = false;
      el('delete').disabled = !id;
      account.disabled = !account.options.length;
    }
  }
  el('url').value = url;
  dialog.querySelector('form').onsubmit = e => {
    e.preventDefault();
    const payload = {id, ...Object.fromEntries(keys.map(k=>[k,el(k).value.trim()]))};
    if (el('password').value) payload.password = el('password').value;
    el('password').value = '';
    sync('',payload);
  };
  el('new').onclick = () => {edit();el('name').focus();};
  account.onchange = () => sync('/select',{id:account.value});
  el('delete').onclick = () => confirm.hidden = false;
  el('keep').onclick = () => confirm.hidden = true;
  el('delete-confirm').onclick = () => sync('/delete',{id});
  dialog.querySelector('.pf-close').onclick = () => dialog.close();
  dialog.onclose = () => {el('password').value='';dialog.remove();};
  document.body.append(dialog);
  dialog.showModal();
  await sync();
}
