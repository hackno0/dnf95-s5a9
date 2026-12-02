// DNF95 GM Workbench v51 — Core Shell, Command Palette, Context Menus & Module 1 (账号与角色 + 同屏发件)
(() => {
  const PAGE_TITLES = {
    accounts: '账号管理',
    mail: '邮件管理',
    activities: '活动排期',
    settings: '全服设置',
    audit_clear: '副本核查',
    cdk: 'CDK 与口令码',
    oplog: 'GM 操作记录'
  };

  const JOB_NAMES = ['男鬼剑', '女格斗', '男神枪', '女魔法', '男圣职', '女神枪', '暗夜使者', '男格斗', '男魔法', '黑暗武士', '缔造者', '女鬼剑', '守护者', '魔枪士', '女圣职', '枪剑士'];

  const state = {
    page: 'accounts',
    username: 'admin',
    loginMode: 'password',
    acctSubTab: 'accounts', // accounts | hosting
    acctPage: 1,
    charPage: 1,
    acctQuery: '',
    charQuery: '',
    sameIpOnly: false,
    charViewMode: 'all',
    filterByAccount: null,
    selectedChars: new Map(),
    workspace: null,
    professions: [],
    // Mail composer state
    itemQuery: '',
    itemKind: '',
    itemResults: [],
    pickedItem: null,
    editingBasketIdx: -1,
    mailBasket: [],
    mailTitle: '管理员礼物',
    mailBody: '你好勇士，这是为你准备的礼物，祝你游戏愉快！',
    mailGold: 0,
    sessionLogs: [],
    // Submodule states
    settingsSub: 'helper_sell',
    settingsSubTab: null,
    opsRulesCache: null,
    mailTab: 'mailbox',
    actTab: 'schedules',
    editingActivity: null,
    auditTab: 'runs',
    cdkTab: 'single_cdk',
    opCategory: 'all'
  };

  function esc(s) {
    return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  function fmtTime(sec) {
    if (!sec) return '—';
    const d = new Date(sec * 1000);
    const p = n => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
  }

  function downloadText(filename, text) {
    const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = filename;
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 1000);
  }

  function toast(msg, ok = true) {
    const wrap = document.getElementById('toastWrap');
    const div = document.createElement('div');
    div.className = 'toast ' + (ok ? 'ok' : 'err');
    div.textContent = msg;
    wrap.appendChild(div);
    setTimeout(() => div.remove(), 3800);
  }

  function logOp(line) {
    const ts = new Date().toTimeString().slice(0, 8);
    state.sessionLogs.unshift(`[${ts}] ${line}`);
    if (state.sessionLogs.length > 200) state.sessionLogs.pop();
    const box = document.getElementById('sessionOpLog');
    if (box) box.textContent = state.sessionLogs.join('\n') || '尚无操作记录。';
  }

  async function api(url, opts = {}) {
    try {
      const headers = Object.assign({ 'Content-Type': 'application/json' }, opts.headers || {});
      const resp = await fetch(url, Object.assign({}, opts, { headers, credentials: 'same-origin' }));
      if (resp.status === 401) {
        showLogin();
        return null;
      }
      const txt = await resp.text();
      try { return JSON.parse(txt); } catch { return { ok: resp.ok, text: txt }; }
    } catch (e) {
      toast('网络请求失败: ' + e.message, false);
      return null;
    }
  }

  // Modal
  let modalConfirmCb = null;
  function openModal(title, bodyHtml, onConfirm, confirmLabel = '确认执行', wide = false) {
    document.getElementById('modalTitle').textContent = title;
    document.getElementById('modalEyebrow').textContent = 'GM 操作确认';
    document.getElementById('modalBody').innerHTML = bodyHtml;
    document.getElementById('modalBox').classList.toggle('wide', !!wide);
    const foot = document.getElementById('modalFoot');
    modalConfirmCb = onConfirm || null;
    foot.innerHTML = onConfirm
      ? `<button class="btn btn-sm" id="mCancelBtn">取消</button><button class="btn btn-sm btn-primary" id="mOkBtn">${esc(confirmLabel)}</button>`
      : `<button class="btn btn-sm btn-primary" id="mCancelBtn">${esc(confirmLabel || '关闭')}</button>`;
    document.getElementById('mCancelBtn').onclick = closeModal;
    if (onConfirm) document.getElementById('mOkBtn').onclick = () => modalConfirmCb && modalConfirmCb();
    document.getElementById('modalMask').classList.add('show');
  }
  function closeModal() {
    document.getElementById('modalMask').classList.remove('show');
    modalConfirmCb = null;
  }

  // Slide-over Drawer
  function openDrawer(title, eyebrow, bodyHtml) {
    document.getElementById('drawerTitle').textContent = title;
    document.getElementById('drawerEyebrow').textContent = eyebrow || '详情';
    document.getElementById('drawerBody').innerHTML = bodyHtml;
    document.getElementById('drawerMask').classList.add('show');
  }
  function closeDrawer() {
    document.getElementById('drawerMask').classList.remove('show');
  }

  // Floating Context Menu
  function hideCtxMenu() {
    const el = document.getElementById('ctxMenu');
    el.classList.add('hidden');
    el.innerHTML = '';
  }
  function showCtxMenu(x, y, headerText, items) {
    const el = document.getElementById('ctxMenu');
    el.innerHTML = `<div class="ctx-head">${esc(headerText)}</div>` + items.map((it, i) =>
      it === 'sep' ? `<div class="ctx-sep"></div>` :
        `<button class="ctx-item ${it.danger ? 'danger' : ''}" data-ctx-i="${i}"><span>${esc(it.label)}</span><span style="opacity:.45;font-size:11px;">${esc(it.hint || '')}</span></button>`
    ).join('');
    el.classList.remove('hidden');
    const rect = el.getBoundingClientRect();
    const px = Math.min(x, window.innerWidth - rect.width - 12);
    const py = Math.min(y, window.innerHeight - rect.height - 12);
    el.style.left = Math.max(8, px) + 'px';
    el.style.top = Math.max(8, py) + 'px';
    el.querySelectorAll('[data-ctx-i]').forEach(btn => {
      btn.onclick = () => {
        const action = items[Number(btn.dataset.ctxI)]?.onClick;
        hideCtxMenu();
        if (action) action();
      };
    });
  }
  document.addEventListener('click', hideCtxMenu);
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape') { hideCtxMenu(); closeCmdPalette(); closeModal(); closeDrawer(); }
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); openCmdPalette(); }
  });

  // Profession catalog helper
  function getProfessionFlatList() {
    const raw = state.professions;
    const out = [];
    if (Array.isArray(raw)) {
      raw.forEach(j => {
        const jobId = j.job ?? j.id ?? 0;
        const baseName = j.name || JOB_NAMES[jobId] || `职业${jobId}`;
        if (Array.isArray(j.branches)) {
          j.branches.forEach(b => {
            const br = b.branch ?? b.growType ?? b.id ?? 0;
            const bName = b.name || b.awakening2 || b.awakening1 || `${baseName} 分支${br}`;
            out.push({ job: jobId, branch: br, label: `${baseName} · ${bName}`, awakenings: b.names || b.awakenings || [bName, b.awakening1 || '一觉', b.awakening2 || '二觉'] });
          });
        } else if (j.growType !== undefined || j.branch !== undefined) {
          out.push({ job: jobId, branch: j.branch ?? j.growType ?? 0, label: `${baseName} · ${j.growName || j.name}` });
        }
      });
    }
    return out;
  }

  function resolveJobName(job, growType) {
    const base = JOB_NAMES[job] || `职业${job}`;
    const flat = getProfessionFlatList();
    const hit = flat.find(x => x.job === Number(job) && x.branch === Number(growType));
    return hit ? hit.label : (growType ? `${base} (${growType})` : base);
  }

  // PVF Item Picker Modal
  function openItemPickerModal(onPick) {
    openModal('从服务端 PVF 检索物品', `
      <div class="form-row" style="margin-bottom:10px;">
        <input id="pickQ" type="text" placeholder="输入物品名或 ID（如 疲劳药 / 异界徽章 / 龙袍 / 840266003）" style="flex:1;" />
        <button class="btn btn-sm btn-primary" id="btnPickSearch">搜索</button>
      </div>
      <div id="pickList" style="max-height:360px;overflow-y:auto;border:1px solid var(--border);border-radius:6px;"></div>
    `, null, '关闭', true);
    const runSearch = async () => {
      const q = document.getElementById('pickQ').value.trim();
      const res = await api('/api/admin/catalog/search?pageSize=40&q=' + encodeURIComponent(q));
      const items = res?.items || [];
      const list = document.getElementById('pickList');
      list.innerHTML = items.length === 0 ? `<div style="padding:20px;text-align:center;color:var(--text-3);">无匹配物品</div>` :
        items.map((it, idx) => `
          <div class="item-row" data-pick-i="${idx}">
            <img class="item-icon" src="/api/admin/catalog/icon/${it.id}" onerror="this.style.visibility='hidden'" />
            <div class="item-name">${esc(it.name)}</div>
            <span class="badge badge-muted">${esc(it.kind || '')}</span>
            <div class="item-id">#${it.id}</div>
            <button class="btn btn-xs btn-primary">选择</button>
          </div>
        `).join('');
      list.querySelectorAll('[data-pick-i]').forEach(row => {
        row.onclick = () => { const picked = items[Number(row.dataset.pickI)]; closeModal(); onPick(picked); };
      });
    };
    document.getElementById('btnPickSearch').onclick = runSearch;
    document.getElementById('pickQ').onkeydown = e => { if (e.key === 'Enter') runSearch(); };
    runSearch();
  }

  // Account & Character Actions
  async function openAccountAction(row, action) {
    const acct = row.account;
    if (action === 'recharge') {
      openModal(`账号充值 · ${acct}`, `
        <div class="info-banner">当前点券 <strong class="mono">${Number(row.cera).toLocaleString()}</strong> · 代币券 <strong class="mono">${Number(row.tokenCera).toLocaleString()}</strong></div>
        <div class="grid-2">
          <div class="field"><label class="field-label">货币类型</label>
            <select id="acCur"><option value="cera">点券 (cera)</option><option value="token-cera">代币券 (token-cera)</option></select>
          </div>
          <div class="field"><label class="field-label">调整方式</label>
            <select id="acOp"><option value="add">增加 (add)</option><option value="set">设置为 (set)</option><option value="sub">扣除 (sub)</option></select>
          </div>
        </div>
        <div class="field"><label class="field-label">数量</label><input id="acAmt" type="number" min="0" value="10000" /></div>
      `, async () => {
        const key = document.getElementById('acCur').value, op = document.getElementById('acOp').value, amount = Number(document.getElementById('acAmt').value);
        const r = await api('/api/admin/gm/account-currency', { method: 'POST', body: JSON.stringify({ account: acct, key, op, amount, confirm: true }) });
        toast(r?.ok ? '账号充值成功' : (r?.error || '失败（账号须至少有 1 个角色）'), !!r?.ok);
        logOp(`账号充值 ${acct} ${key} ${op} ${amount} -> ${r?.ok ? 'OK' : r?.error}`);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认充值');
    } else if (action === 'password') {
      openModal(`重置密码 · ${acct}`, `
        <div class="field"><label class="field-label">新登录密码（6–64 位）</label><input id="acPwd" type="password" placeholder="输入新密码" /></div>
      `, async () => {
        const password = document.getElementById('acPwd').value;
        const r = await api('/api/admin/gm/accounts/password', { method: 'POST', body: JSON.stringify({ account: acct, password, revision: row.revision || 0, confirm: true }) });
        toast(r?.ok ? `已重置账号 ${acct} 密码` : (r?.error || '改密失败'), !!r?.ok);
        logOp(`改密 ${acct} -> ${r?.ok ? 'OK' : r?.error}`);
        if (r?.ok) closeModal();
      }, '确认改密');
    } else if (action === 'ban') {
      openModal(`封禁账号 · ${acct}`, `
        <div class="field"><label class="field-label">封禁原因</label><input id="acBanReason" type="text" value="违规操作" /></div>
        <div class="field"><label class="field-label">封禁时长（小时，留空为永久封禁）</label><input id="acBanHrs" type="number" min="1" placeholder="永久" /></div>
      `, async () => {
        const hrs = document.getElementById('acBanHrs').value.trim();
        const r = await api('/api/admin/bans', { method: 'POST', body: JSON.stringify({ targetType: 'account', targetValue: acct, reason: document.getElementById('acBanReason').value.trim(), durationHours: hrs ? Number(hrs) : null }) });
        toast(r?.ok ? `已封禁账号 ${acct} 并断开在线连接` : '封禁失败', !!r?.ok);
        logOp(`封禁账号 ${acct} -> ${r?.ok ? 'OK' : 'ERR'}`);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认封禁');
    } else if (action === 'unban') {
      const bansRes = await api('/api/admin/bans');
      const active = (bansRes?.bans || []).filter(b => !b.revokedAt && b.targetType === 'account' && b.targetValue.toLowerCase() === acct.toLowerCase());
      for (const b of active) await api(`/api/admin/bans/${b.id}/revoke`, { method: 'POST' });
      if (row.disabled) await api('/api/admin/gm/accounts/status', { method: 'POST', body: JSON.stringify({ account: acct, disabled: false, revision: row.revision || 0, confirm: true }) });
      toast(`已解除账号 ${acct} 的封禁`, true);
      logOp(`解除封禁 ${acct} -> OK`);
      renderCurrentPage();
    } else if (action === 'privilege') {
      openModal(`开通特权卡 · ${acct}`, `
        <div class="field"><label class="field-label">开通天数（留空为永久特权）</label><input id="acPrivDays" type="number" min="1" value="30" /></div>
      `, async () => {
        const dRaw = document.getElementById('acPrivDays').value.trim();
        const r = await api('/api/admin/privilege/grant', { method: 'POST', body: JSON.stringify({ account: acct, days: dRaw ? Number(dRaw) : null, note: 'GM账号右键开通' }) });
        toast(r?.ok ? `已为 ${acct} 开通特权卡` : '开通失败', !!r?.ok);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认开通');
    } else if (action === 'kick') {
      const r = await api('/api/admin/gm/disconnect', { method: 'POST', body: JSON.stringify({ account: acct, confirm: true }) });
      toast(r?.ok ? `已断开 ${acct} 连接` : (r?.error || '账号不在线'), !!r?.ok);
      logOp(`踢下线 ${acct} -> ${r?.ok ? 'OK' : r?.error}`);
    }
  }

  async function openCharAction(ch, action) {
    const acct = ch.account, cname = ch.name;
    if (action === 'mail') {
      state.selectedChars.set(`${acct}/${cname}`, { account: acct, name: cname });
      renderCurrentPage();
      setTimeout(() => document.getElementById('inpItemQ')?.focus(), 80);
      toast(`已定位收件角色：${cname}`, true);
      return;
    }
    if (action === 'inventory') {
      window.openInventoryDrawer(acct, cname, ch.id, gm);
      return;
    }
    if (action === 'wallet') {
      const wRes = await api(`/api/admin/gm/characters/${encodeURIComponent(acct)}/${encodeURIComponent(cname)}/wallet`);
      const wData = wRes?.data || wRes || {};
      const curGold = wData.gold ?? ch.gold ?? 0;
      openModal(`修改资产 · ${cname} (${acct})`, `
        <div class="info-banner">点券/代币券/账号金库为账号共享，背包金币仅属于当前角色。当前背包金币：<strong class="mono">${Number(curGold).toLocaleString()}</strong></div>
        <div class="grid-2">
          <div class="field"><label class="field-label">资产类型</label>
            <select id="cwType">
              <option value="gold">角色背包金币 (设为)</option>
              <option value="vault-gold">账号金库金币</option>
              <option value="cera">账号点券 (cera)</option>
              <option value="token-cera">账号代币券 (token-cera)</option>
            </select>
          </div>
          <div class="field"><label class="field-label">调整方式</label>
            <select id="cwOp"><option value="set">设置为 (set)</option><option value="add">增加 (add)</option><option value="sub">扣除 (sub)</option></select>
          </div>
        </div>
        <div class="field"><label class="field-label">数值</label><input id="cwVal" type="number" min="0" max="2147483647" value="${curGold}" /></div>
      `, async () => {
        const tp = document.getElementById('cwType').value, op = document.getElementById('cwOp').value, val = Number(document.getElementById('cwVal').value) || 0;
        let r;
        if (tp === 'gold') r = await api('/api/admin/gm/gold', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, gold: val, confirm: true }) });
        else if (tp === 'vault-gold') r = await api('/api/admin/gm/vault-gold', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, op, amount: val, confirm: true }) });
        else r = await api('/api/admin/gm/currency', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, key: tp, op, amount: val, confirm: true }) });
        toast(r?.ok ? '资产修改成功' : (r?.error || '失败'), !!r?.ok);
        logOp(`修改资产 ${acct}/${cname} ${tp} ${op} ${val} -> ${r?.ok ? 'OK' : r?.error}`);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认修改');
      return;
    }
    if (action === 'sptp') {
      const pRes = await api(`/api/admin/gm/characters/${encodeURIComponent(acct)}/${encodeURIComponent(cname)}/points`);
      const pData = pRes?.data || {};
      openModal(`修改 SP / TP · ${cname}`, `
        <div class="info-banner">设置角色额外 SP / TP 点数（0–50000），在线角色保存后立即生效。留空表示不修改该项。</div>
        <div class="grid-2">
          <div class="field"><label class="field-label">额外 SP（当前：${pData.extraSp ?? pData.sp ?? '—'}）</label><input id="chSp" type="number" min="0" max="50000" placeholder="留空不改" /></div>
          <div class="field"><label class="field-label">额外 TP（当前：${pData.extraTp ?? pData.tp ?? '—'}）</label><input id="chTp" type="number" min="0" max="50000" placeholder="留空不改" /></div>
        </div>
      `, async () => {
        const spRaw = document.getElementById('chSp').value.trim(), tpRaw = document.getElementById('chTp').value.trim();
        if (!spRaw && !tpRaw) return toast('请至少填写 SP 或 TP', false);
        let ok = true;
        if (spRaw) { const r = await api('/api/admin/gm/sp', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, value: Number(spRaw), confirm: true }) }); if (!r?.ok) { ok = false; toast(r?.error || 'SP 修改失败', false); } }
        if (tpRaw) { const r = await api('/api/admin/gm/tp', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, value: Number(tpRaw), confirm: true }) }); if (!r?.ok) { ok = false; toast(r?.error || 'TP 修改失败', false); } }
        if (ok) { toast('SP / TP 已保存', true); logOp(`修改 SP/TP ${acct}/${cname} SP=${spRaw || '-'} TP=${tpRaw || '-'} -> OK`); closeModal(); }
      }, '确认修改');
      return;
    }
    if (action === 'job') {
      const flat = getProfessionFlatList().filter(x => x.job === Number(ch.job));
      openModal(`角色转职觉醒 · ${cname}`, `
        <div class="field"><label class="field-label">当前基础职业</label><input type="text" readonly value="${esc(JOB_NAMES[ch.job] || '职业 ' + ch.job)} (Job ${ch.job})" /></div>
        <div class="grid-2">
          <div class="field"><label class="field-label">转职分支</label>
            ${flat.length > 0
              ? `<select id="cjBr">${flat.map(x => `<option value="${x.branch}" ${x.branch === Number(ch.growType) ? 'selected' : ''}>${esc(x.label)} (分支 ${x.branch})</option>`).join('')}</select>`
              : `<input id="cjBr" type="number" min="0" max="5" value="${ch.growType || 1}" />`}
          </div>
          <div class="field"><label class="field-label">觉醒阶段</label>
            <select id="cjAw"><option value="0">0 · 未觉醒</option><option value="1">1 · 一次觉醒</option><option value="2" selected>2 · 二次觉醒</option></select>
          </div>
        </div>
      `, async () => {
        const r = await api('/api/admin/gm/job', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, branch: Number(document.getElementById('cjBr').value), awakening: Number(document.getElementById('cjAw').value), confirm: true }) });
        toast(r?.ok ? '转职觉醒成功' : (r?.error || '失败'), !!r?.ok);
        logOp(`转职觉醒 ${acct}/${cname} -> ${r?.ok ? 'OK' : r?.error}`);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认转职');
      return;
    }
    if (action === 'rename') {
      openModal(`角色改名 · ${cname}`, `
        <div class="info-banner">若角色正在游戏中，系统会自动先强制小退再改名，改名后重新进图即生效。</div>
        <div class="field"><label class="field-label">新角色名称（1–32 字符，不含空白）</label><input id="chNewName" type="text" value="${esc(cname)}" /></div>
      `, async () => {
        const newName = document.getElementById('chNewName').value.trim();
        if (!newName || newName === cname) return toast('请输入不同的新角色名', false);
        const r = await api('/api/admin/gm/characters/rename', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, newName, returnFirst: true, confirm: true }) });
        toast(r?.ok ? `已改名为 ${newName}` : (r?.error || '改名失败'), !!r?.ok);
        logOp(`改名 ${cname} -> ${newName}: ${r?.ok ? 'OK' : r?.error}`);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认改名');
      return;
    }
    if (action === 'level') {
      openModal(`等级修改 · ${cname}`, `
        <div class="grid-2">
          <div class="field"><label class="field-label">目标等级 (1–95)</label><input id="chLvl" type="number" min="1" max="95" value="${ch.level}" /></div>
          <div class="field"><label class="field-label">同步剧情等级 (可选，0–95)</label><input id="chStory" type="number" min="0" max="95" placeholder="留空不改" /></div>
        </div>
      `, async () => {
        const lvl = Number(document.getElementById('chLvl').value);
        const r = await api('/api/admin/gm/level', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, level: lvl, confirm: true }) });
        const stRaw = document.getElementById('chStory').value.trim();
        if (r?.ok && stRaw !== '') await api('/api/admin/gm/story', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, level: Number(stRaw), confirm: true }) });
        toast(r?.ok ? `等级已更新为 Lv.${lvl}` : (r?.error || '失败'), !!r?.ok);
        logOp(`等级修改 ${acct}/${cname} -> Lv.${lvl}`);
        if (r?.ok) { closeModal(); renderCurrentPage(); }
      }, '确认修改');
      return;
    }
    if (action === 'black-diamond') {
      openModal(`黑钻会员设置 · ${cname}`, `
        <div class="field"><label class="field-label">黑钻有效天数（0–3650，填 0 清空）</label><input id="chBd" type="number" min="0" max="3650" value="30" /></div>
      `, async () => {
        const days = Number(document.getElementById('chBd').value) || 0;
        const r = await api('/api/admin/gm/black-diamond', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, days, confirm: true }) });
        toast(r?.ok ? `黑钻已设为 ${days} 天` : (r?.error || '失败'), !!r?.ok);
        if (r?.ok) closeModal();
      }, '确认设置');
      return;
    }
    if (action === 'kick') {
      const r = await api('/api/admin/gm/kick', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, confirm: true }) });
      toast(r?.ok ? '已让角色强制回选角界面' : (r?.error || '角色不在线'), !!r?.ok);
      logOp(`强制小退 ${acct}/${cname} -> ${r?.ok ? 'OK' : r?.error}`);
      return;
    }
    if (action === 'unlock') {
      const r = await api('/api/admin/gm/equip-slots', { method: 'POST', body: JSON.stringify({ account: acct, name: cname, flags: 19, returnFirst: true, confirm: true }) });
      toast(r?.ok ? '已解锁辅助装备/魔法石/耳环三槽' : (r?.error || '解锁失败'), !!r?.ok);
      logOp(`解锁三槽 ${acct}/${cname} -> ${r?.ok ? 'OK' : r?.error}`);
    }
  }

  const gm = { state, esc, fmtTime, downloadText, toast, logOp, api, openModal, closeModal, openDrawer, closeDrawer, openItemPickerModal, getProfessionFlatList, openCharAction, renderCurrentPage };

  // =========================================================================
  // 模块 1：账号管理（账号与角色同屏工作台 + 玩家离线托管）
  // =========================================================================
  async function renderAccountsPage(box) {
    box.innerHTML = `
      <div class="page-head">
        <div>
          <h2>账号管理</h2>
          <div class="page-sub">查询玩家、调整角色、管理背包/仓库、配置强化增幅附件并发送邮件，在同一屏高效完成。</div>
        </div>
        <div class="page-actions">
          <button class="btn btn-sm" id="btnOpenMoreCharOps">更多角色操作…</button>
        </div>
      </div>
      <div class="tab-strip">
        <button class="tab-btn ${state.acctSubTab === 'accounts' ? 'active' : ''}" data-asub="accounts">账号与角色</button>
        <button class="tab-btn ${state.acctSubTab === 'hosting' ? 'active' : ''}" data-asub="hosting">玩家离线托管</button>
      </div>
      <div id="acctMainBody"></div>
    `;
    box.querySelectorAll('[data-asub]').forEach(b => { b.onclick = () => { state.acctSubTab = b.dataset.asub; renderAccountsPage(box); }; });
    document.getElementById('btnOpenMoreCharOps').onclick = () => window.openMoreCharOpsModal(gm, () => renderAccountsPage(box));

    const body = document.getElementById('acctMainBody');
    if (state.acctSubTab === 'hosting') {
      await window.renderHostingTab(body, gm);
      return;
    }

    const ws = await api('/api/admin/gm-accounts-workspace');
    if (ws?.ok) {
      state.workspace = ws;
      if (Array.isArray(ws.professions) && ws.professions.length) state.professions = ws.professions;
    }
    const stats = state.workspace?.stats || { todayRegistrations: 0, onlineAccounts: 0, totalAccounts: 0, totalCharacters: 0 };
    const allAccts = state.workspace?.accounts || [];
    const allChars = state.workspace?.characters || [];

    const aq = state.acctQuery.trim().toLowerCase();
    const accts = allAccts.filter(a => {
      if (state.sameIpOnly && (a.sameIpCount || 0) < 2) return false;
      if (aq && !a.account.toLowerCase().includes(aq) && !(a.lastIp || '').includes(aq)) return false;
      return true;
    });
    const PAGE_SIZE = 50;
    const maxAcctPage = Math.max(1, Math.ceil(accts.length / PAGE_SIZE));
    state.acctPage = Math.min(state.acctPage, maxAcctPage);
    const pagedAccts = accts.slice((state.acctPage - 1) * PAGE_SIZE, state.acctPage * PAGE_SIZE);

    const cq = state.charQuery.trim().toLowerCase();
    const chars = allChars.filter(c => {
      if (state.filterByAccount && c.account.toLowerCase() !== state.filterByAccount.toLowerCase()) return false;
      if (state.charViewMode === 'online' && !c.online) return false;
      if (cq && !c.name.toLowerCase().includes(cq) && !c.account.toLowerCase().includes(cq) && String(c.id) !== cq) return false;
      return true;
    });
    const maxCharPage = Math.max(1, Math.ceil(chars.length / PAGE_SIZE));
    state.charPage = Math.min(state.charPage, maxCharPage);
    const pagedChars = chars.slice((state.charPage - 1) * PAGE_SIZE, state.charPage * PAGE_SIZE);

    body.innerHTML = `
      <div class="toolbar-bar">
        <div class="form-row">
          <input id="inpAcctSearch" type="text" placeholder="搜索账号 / IP…" value="${esc(state.acctQuery)}" style="width:185px;" />
          <div class="stats-inline">
            <span>今日注册<strong>${stats.todayRegistrations}</strong></span>
            <span>在线账号<strong style="color:var(--emerald)">${stats.onlineAccounts}</strong></span>
            <span>账号<strong>${stats.totalAccounts}</strong></span>
            <span>角色<strong>${stats.totalCharacters}</strong></span>
          </div>
        </div>
        <div class="form-row">
          <input id="inpCharSearch" type="text" placeholder="搜索角色名 / ID…" value="${esc(state.charQuery)}" style="width:175px;" />
          <button class="btn btn-sm btn-primary" id="btnDoSearch">查询</button>
        </div>
      </div>

      <div class="grid-2">
        <!-- 左侧账号列表 -->
        <div class="card compact">
          <div class="card-head">
            <div class="card-title">账号列表 <span class="card-hint">双击筛选角色 · 右键管理</span></div>
            <div class="form-row">
              <button class="btn btn-xs ${state.sameIpOnly ? 'btn-active' : ''}" id="btnSameIp">相同 IP 账号</button>
              <button class="btn btn-xs btn-primary" id="btnAddAcct">+ 注册账号</button>
            </div>
          </div>
          <div class="table-wrap" style="height:224px;">
            <table>
              <thead><tr><th style="width:34px;">#</th><th>账号</th><th>会话</th><th>点券</th><th>代币券</th><th>角色</th><th>最近 IP / 时间</th><th style="width:36px;"></th></tr></thead>
              <tbody>
                ${pagedAccts.length === 0 ? `<tr><td colspan="8" style="text-align:center;color:var(--text-3);padding:24px;">没有匹配账号</td></tr>` :
                  pagedAccts.map((a, idx) => `
                    <tr class="${state.filterByAccount === a.account ? 'row-selected' : ''}" data-acct-row="${idx}">
                      <td class="mono" style="color:var(--text-3);">${(state.acctPage - 1) * PAGE_SIZE + idx + 1}</td>
                      <td>
                        <strong>${esc(a.account)}</strong>
                        ${a.hasPrivilege ? '<span class="badge badge-hook" style="margin-left:3px;">特权</span>' : ''}
                        ${a.banned || a.disabled ? '<span class="badge badge-danger" style="margin-left:3px;">封禁</span>' : ''}
                      </td>
                      <td><span class="badge ${a.online ? 'badge-live' : 'badge-muted'}">${a.online ? '在线' : '离线'}</span></td>
                      <td class="mono">${Number(a.cera).toLocaleString()}</td>
                      <td class="mono">${Number(a.tokenCera).toLocaleString()}</td>
                      <td class="mono">${a.characters}</td>
                      <td class="mono" style="font-size:11px;color:var(--text-3);" title="${esc(fmtTime(a.lastLoginAt))}">${esc(a.lastIp || '—')}</td>
                      <td><button class="btn btn-xs" data-acct-menu="${idx}" title="更多操作">···</button></td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
          <div class="table-foot">
            <span>显示 ${pagedAccts.length} / ${accts.length} 个账号</span>
            <div class="form-row">
              <button class="btn btn-xs" id="acctPrev" ${state.acctPage <= 1 ? 'disabled' : ''}>上一页</button>
              <span class="mono">${state.acctPage} / ${maxAcctPage}</span>
              <button class="btn btn-xs" id="acctNext" ${state.acctPage >= maxAcctPage ? 'disabled' : ''}>下一页</button>
            </div>
          </div>
        </div>

        <!-- 右侧角色列表 -->
        <div class="card compact">
          <div class="card-head">
            <div class="card-title">角色列表 <span class="card-hint">${state.filterByAccount ? `所属: ${esc(state.filterByAccount)}` : (state.charViewMode === 'online' ? '当前在线角色' : '全部角色 · 右键操作')}</span></div>
            <div class="form-row">
              ${state.filterByAccount ? `<button class="btn btn-xs" id="btnClearAcctFilter">清除</button>` : ''}
              <button class="btn btn-xs ${state.charViewMode === 'all' ? 'btn-active' : ''}" id="btnCharAll">全部</button>
              <button class="btn btn-xs ${state.charViewMode === 'online' ? 'btn-active' : ''}" id="btnCharOn">在线</button>
            </div>
          </div>
          <div class="table-wrap" style="height:224px;">
            <table>
              <thead><tr><th style="width:28px;"><input type="checkbox" id="chkAllChars" /></th><th>账号</th><th>角色名</th><th>职业</th><th>等级</th><th>状态</th><th style="width:36px;"></th></tr></thead>
              <tbody>
                ${pagedChars.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:24px;">没有匹配角色</td></tr>` :
                  pagedChars.map((c, idx) => {
                    const key = `${c.account}/${c.name}`;
                    const checked = state.selectedChars.has(key);
                    return `
                      <tr class="${checked ? 'row-selected' : ''}" data-char-row="${idx}">
                        <td onclick="event.stopPropagation()"><input type="checkbox" data-char-chk="${esc(key)}" data-acct="${esc(c.account)}" data-cname="${esc(c.name)}" ${checked ? 'checked' : ''} /></td>
                        <td class="mono" style="color:var(--text-3);">${esc(c.account)}</td>
                        <td><strong>${esc(c.name)}</strong></td>
                        <td style="font-size:11.5px;">${esc(resolveJobName(c.job, c.growType))}</td>
                        <td class="mono">${c.level}</td>
                        <td><span class="badge ${c.online ? 'badge-live' : 'badge-muted'}">${c.online ? '在线' : '离线'}</span></td>
                        <td><button class="btn btn-xs" data-char-menu="${idx}" title="角色菜单">···</button></td>
                      </tr>
                    `;
                  }).join('')}
              </tbody>
            </table>
          </div>
          <div class="table-foot">
            <span>已勾选 <strong class="mono">${state.selectedChars.size}</strong> 个角色</span>
            <div class="form-row">
              <button class="btn btn-xs" id="charPrev" ${state.charPage <= 1 ? 'disabled' : ''}>上一页</button>
              <span class="mono">${state.charPage} / ${maxCharPage}</span>
              <button class="btn btn-xs" id="charNext" ${state.charPage >= maxCharPage ? 'disabled' : ''}>下一页</button>
            </div>
          </div>
        </div>
      </div>

      <!-- 下方三栏同屏发件工作区 -->
      <div class="grid-mail">
        <!-- 栏 1：PVF 物品检索 -->
        <div class="card compact" style="display:flex;flex-direction:column;">
          <div class="card-head">
            <div class="card-title">物品检索 <span class="card-hint">服务端 PVF 实时索引</span></div>
          </div>
          <div class="form-row" style="margin-bottom:6px;">
            <input id="inpItemQ" type="text" placeholder="名称 / 精确物品 ID…" value="${esc(state.itemQuery)}" style="flex:1;" />
            <button class="btn btn-sm btn-primary" id="btnItemSearch">搜索</button>
          </div>
          <div class="form-row" style="margin-bottom:8px;">
            ${[['', '全部'], ['equipment', '装备'], ['stackable', '道具']].map(([k, lbl]) => `
              <button class="btn btn-xs ${state.itemKind === k ? 'btn-active' : ''}" data-ikind="${k}">${lbl}</button>
            `).join('')}
          </div>
          <div id="itemSearchList" style="flex:1;min-height:190px;max-height:220px;overflow-y:auto;border:1px solid var(--border);border-radius:6px;background:var(--bg-input);">
            ${renderItemSearchRows()}
          </div>
        </div>

        <!-- 栏 2：物品打造参数 -->
        <div class="card compact">
          <div class="card-head">
            <div class="card-title">${state.editingBasketIdx >= 0 ? '编辑附件 #' + (state.editingBasketIdx + 1) : '物品参数'}</div>
            ${state.editingBasketIdx >= 0 ? `<button class="btn btn-xs" id="btnCancelEditBasket">取消编辑</button>` : ''}
          </div>
          <div id="pickedItemHeader" class="form-row" style="padding:6px 8px;border-radius:6px;background:var(--bg-input);border:1px solid var(--border);margin-bottom:8px;min-height:36px;">
            ${state.pickedItem ? `<img class="item-icon" src="/api/admin/catalog/icon/${state.pickedItem.id}" onerror="this.style.visibility='hidden'" /><div><div style="font-weight:600;font-size:12px;">${esc(state.pickedItem.name)}</div><div class="item-id">#${state.pickedItem.id}</div></div>` : `<span class="card-hint">选择左侧物品或直接输入物品 ID</span>`}
          </div>
          <div class="grid-2" style="gap:7px;">
            <div class="field" style="margin:0;"><label class="field-label">物品 ID</label><input id="pItemId" type="number" class="mono" value="${state.pickedItem?.id || ''}" /></div>
            <div class="field" style="margin:0;"><label class="field-label">数量 (1–99999)</label><input id="pItemQty" type="number" min="1" max="99999" value="1" /></div>
            <div class="field" style="margin:0;"><label class="field-label">强化 (0–31)</label><input id="pItemUp" type="number" min="0" max="31" value="0" /></div>
            <div class="field" style="margin:0;"><label class="field-label">锻造 (0–8)</label><input id="pItemRef" type="number" min="0" max="99" value="0" /></div>
            <div class="field" style="margin:0;"><label class="field-label">增幅数值</label><input id="pItemAmpVal" type="number" min="0" value="0" /></div>
            <div class="field" style="margin:0;"><label class="field-label">增幅属性</label>
              <select id="pItemAmpType"><option value="0">无</option><option value="1">体力</option><option value="2">精神</option><option value="3">力量</option><option value="4">智力</option></select>
            </div>
            <div class="field" style="margin:0;"><label class="field-label">装备品级</label>
              <select id="pItemQual"><option value="">默认</option><option value="100">最上级 (100%)</option><option value="90">上级 (90)</option><option value="80">中级 (80)</option></select>
            </div>
            <div class="field" style="margin:0;"><label class="field-label">绑定 / 期限</label>
              <select id="pItemBind"><option value="default">按物品规则</option><option value="unseal">立即解封</option><option value="forever">去除期限</option></select>
            </div>
          </div>
          <button class="btn btn-primary btn-block" id="btnAddToBasket" style="margin-top:9px;padding:6px;">${state.editingBasketIdx >= 0 ? '更新此附件' : '加入右侧附件 →'}</button>
        </div>

        <!-- 栏 3：邮件附件篮 & 发送 -->
        <div class="card compact" style="display:flex;flex-direction:column;">
          <div class="card-head">
            <div class="card-title">邮件附件 <span class="mono" style="color:var(--accent-hover);">${state.mailBasket.length} / 20</span></div>
            <div class="form-row">
              <span class="badge badge-accent">收件人: ${state.selectedChars.size}</span>
              <button class="btn btn-xs" id="btnClearBasket">清空</button>
            </div>
          </div>
          <div class="table-wrap" style="height:132px;margin-bottom:8px;">
            <table>
              <thead><tr><th>物品</th><th>数量</th><th>打造</th><th>品级</th><th style="width:76px;">操作</th></tr></thead>
              <tbody>
                ${state.mailBasket.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:30px;">添加物品附件，或仅填写金币发送</td></tr>` :
                  state.mailBasket.map((b, i) => `
                    <tr>
                      <td><strong>${esc(b.name || '#' + b.itemId)}</strong> <span class="item-id">#${b.itemId}</span></td>
                      <td class="mono">${b.count}</td>
                      <td class="mono">+${b.upgrade}/锻${b.refine}${b.amp ? '/' + b.amp : ''}</td>
                      <td class="mono">${b.quality || '默认'}</td>
                      <td>
                        <button class="btn btn-xs" data-ed-basket="${i}">改</button>
                        <button class="btn btn-xs btn-danger" data-rm-basket="${i}">✕</button>
                      </td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
          <div class="grid-2" style="gap:7px;">
            <div class="field" style="margin-bottom:6px;"><label class="field-label">邮件标题</label><input id="inpMailTitle" type="text" value="${esc(state.mailTitle)}" /></div>
            <div class="field" style="margin-bottom:6px;"><label class="field-label">随附金币 (0–20亿)</label><input id="inpMailGold" type="number" min="0" max="2000000000" value="${state.mailGold}" /></div>
          </div>
          <div class="field" style="margin-bottom:8px;"><label class="field-label">邮件正文</label><input id="inpMailBody" type="text" value="${esc(state.mailBody)}" /></div>
          <div class="form-row" style="justify-content:space-between;">
            <div class="form-row">
              <button class="btn btn-xs" id="btnLoadTpl">载入模板</button>
              <button class="btn btn-xs" id="btnSaveTpl">保存模板</button>
            </div>
            <div class="form-row">
              <button class="btn btn-sm" id="btnSendOnline">发全部在线</button>
              <button class="btn btn-sm btn-primary" id="btnSendSelected">发送选中角色</button>
            </div>
          </div>
        </div>
      </div>

      <!-- 底部会话操作流 -->
      <div class="card compact">
        <div class="card-head" style="margin-bottom:6px;">
          <div class="card-title">会话操作流 <span class="card-hint">本次会话最近 200 条执行回执</span></div>
          <button class="btn btn-xs" id="btnCopyLog">复制日志</button>
        </div>
        <div class="log-viewer" id="sessionOpLog" style="max-height:92px;">${esc(state.sessionLogs.join('\n') || '尚无操作记录。')}</div>
      </div>
    `;

    // Bind Account & Character search / pagination / context menus
    const bindSearch = () => {
      state.acctQuery = document.getElementById('inpAcctSearch').value;
      state.charQuery = document.getElementById('inpCharSearch').value;
      state.acctPage = 1; state.charPage = 1;
      renderAccountsPage(box);
    };
    document.getElementById('btnDoSearch').onclick = bindSearch;
    document.getElementById('inpAcctSearch').onkeydown = e => { if (e.key === 'Enter') bindSearch(); };
    document.getElementById('inpCharSearch').onkeydown = e => { if (e.key === 'Enter') bindSearch(); };
    document.getElementById('btnSameIp').onclick = () => { state.sameIpOnly = !state.sameIpOnly; state.acctPage = 1; renderAccountsPage(box); };
    document.getElementById('btnCharAll').onclick = () => { state.charViewMode = 'all'; state.charPage = 1; renderAccountsPage(box); };
    document.getElementById('btnCharOn').onclick = () => { state.charViewMode = 'online'; state.charPage = 1; renderAccountsPage(box); };
    if (document.getElementById('btnClearAcctFilter')) document.getElementById('btnClearAcctFilter').onclick = () => { state.filterByAccount = null; state.charPage = 1; renderAccountsPage(box); };
    document.getElementById('acctPrev').onclick = () => { state.acctPage--; renderAccountsPage(box); };
    document.getElementById('acctNext').onclick = () => { state.acctPage++; renderAccountsPage(box); };
    document.getElementById('charPrev').onclick = () => { state.charPage--; renderAccountsPage(box); };
    document.getElementById('charNext').onclick = () => { state.charPage++; renderAccountsPage(box); };

    const openAcctMenu = (ev, row) => {
      ev.preventDefault(); ev.stopPropagation();
      showCtxMenu(ev.clientX, ev.clientY, `账号 · ${row.account}`, [
        { label: '充值（点券 / 代币券）', onClick: () => openAccountAction(row, 'recharge') },
        { label: '重置登录密码', onClick: () => openAccountAction(row, 'password') },
        { label: '开通 / 续期特权卡', onClick: () => openAccountAction(row, 'privilege') },
        'sep',
        { label: '踢账号下线', onClick: () => openAccountAction(row, 'kick') },
        row.banned || row.disabled
          ? { label: '解除封禁', onClick: () => openAccountAction(row, 'unban') }
          : { label: '封禁账号', danger: true, onClick: () => openAccountAction(row, 'ban') }
      ]);
    };
    body.querySelectorAll('[data-acct-row]').forEach(tr => {
      const row = pagedAccts[Number(tr.dataset.acctRow)];
      tr.ondblclick = () => { state.filterByAccount = row.account; state.charViewMode = 'all'; state.charPage = 1; renderAccountsPage(box); };
      tr.oncontextmenu = ev => openAcctMenu(ev, row);
    });
    body.querySelectorAll('[data-acct-menu]').forEach(b => {
      b.onclick = ev => openAcctMenu(ev, pagedAccts[Number(b.dataset.acctMenu)]);
    });

    const openChMenu = (ev, ch) => {
      ev.preventDefault(); ev.stopPropagation();
      showCtxMenu(ev.clientX, ev.clientY, `角色 · ${ch.name} (${ch.account})`, [
        { label: '发送邮件给该角色', onClick: () => openCharAction(ch, 'mail') },
        { label: '修改资产（金币/金库/点券）', onClick: () => openCharAction(ch, 'wallet') },
        { label: '修改 SP / TP', onClick: () => openCharAction(ch, 'sptp') },
        { label: '角色转职觉醒', onClick: () => openCharAction(ch, 'job') },
        { label: '等级与剧情进度', onClick: () => openCharAction(ch, 'level') },
        { label: '角色改名', onClick: () => openCharAction(ch, 'rename') },
        { label: '设置黑钻天数', onClick: () => openCharAction(ch, 'black-diamond') },
        'sep',
        { label: '查看 / 编辑背包与仓库', onClick: () => openCharAction(ch, 'inventory') },
        { label: '解锁装备三槽（辅/魔/耳）', onClick: () => openCharAction(ch, 'unlock') },
        { label: '强制回选角（小退）', danger: true, onClick: () => openCharAction(ch, 'kick') }
      ]);
    };
    body.querySelectorAll('[data-char-row]').forEach(tr => {
      tr.oncontextmenu = ev => openChMenu(ev, pagedChars[Number(tr.dataset.charRow)]);
    });
    body.querySelectorAll('[data-char-menu]').forEach(b => {
      b.onclick = ev => openChMenu(ev, pagedChars[Number(b.dataset.charMenu)]);
    });

    body.querySelectorAll('[data-char-chk]').forEach(chk => {
      chk.onchange = () => {
        const key = chk.dataset.charChk;
        if (chk.checked) state.selectedChars.set(key, { account: chk.dataset.acct, name: chk.dataset.cname });
        else state.selectedChars.delete(key);
        renderAccountsPage(box);
      };
    });
    document.getElementById('chkAllChars').onchange = e => {
      pagedChars.forEach(c => {
        const key = `${c.account}/${c.name}`;
        if (e.target.checked) state.selectedChars.set(key, { account: c.account, name: c.name });
        else state.selectedChars.delete(key);
      });
      renderAccountsPage(box);
    };

    document.getElementById('btnAddAcct').onclick = () => {
      openModal('GM 注册新账号', `
        <div class="info-banner">管理员建号绕过注册限制，自动按服务端规则写入账号库。</div>
        <div class="field"><label class="field-label">账号名（3–30 位字母/数字/下划线）</label><input id="mRegAcc" type="text" /></div>
        <div class="field"><label class="field-label">初始密码（至少 6 位）</label><input id="mRegPwd" type="password" /></div>
      `, async () => {
        const account = document.getElementById('mRegAcc').value.trim(), password = document.getElementById('mRegPwd').value;
        const r = await api('/api/admin/gm/accounts/register', { method: 'POST', body: JSON.stringify({ account, password, revision: 0, confirm: true }) });
        if (r?.ok) { closeModal(); toast(`账号 ${account} 注册成功`, true); logOp(`注册账号 ${account} -> OK`); renderAccountsPage(box); }
        else toast(r?.error || '注册失败', false);
      }, '创建账号');
    };

    // Item search & mail basket
    const bindItemClicks = () => {
      body.querySelectorAll('[data-item-idx]').forEach(el => {
        el.onclick = () => {
          state.pickedItem = state.itemResults[Number(el.dataset.itemIdx)];
          document.getElementById('pItemId').value = state.pickedItem.id;
          document.getElementById('pickedItemHeader').innerHTML = `<img class="item-icon" src="/api/admin/catalog/icon/${state.pickedItem.id}" onerror="this.style.visibility='hidden'" /><div><div style="font-weight:600;font-size:12px;">${esc(state.pickedItem.name)}</div><div class="item-id">#${state.pickedItem.id}</div></div>`;
        };
      });
    };
    const doItemSearch = async () => {
      state.itemQuery = document.getElementById('inpItemQ').value.trim();
      const res = await api(`/api/admin/catalog/search?pageSize=50&q=${encodeURIComponent(state.itemQuery)}&kind=${encodeURIComponent(state.itemKind)}`);
      state.itemResults = res?.items || [];
      document.getElementById('itemSearchList').innerHTML = renderItemSearchRows();
      bindItemClicks();
    };
    bindItemClicks();
    document.getElementById('btnItemSearch').onclick = doItemSearch;
    document.getElementById('inpItemQ').onkeydown = e => { if (e.key === 'Enter') doItemSearch(); };
    body.querySelectorAll('[data-ikind]').forEach(b => { b.onclick = () => { state.itemKind = b.dataset.ikind; doItemSearch(); renderAccountsPage(box); }; });

    if (document.getElementById('btnCancelEditBasket')) {
      document.getElementById('btnCancelEditBasket').onclick = () => { state.editingBasketIdx = -1; renderAccountsPage(box); };
    }
    document.getElementById('btnAddToBasket').onclick = () => {
      if (state.editingBasketIdx < 0 && state.mailBasket.length >= 20) return toast('一封邮件最多 20 个附件', false);
      const itemId = Number(document.getElementById('pItemId').value);
      if (!itemId || itemId <= 0) return toast('请先选择物品或输入有效物品 ID', false);
      const count = Math.max(1, Number(document.getElementById('pItemQty').value) || 1);
      const upgrade = Math.max(0, Math.min(31, Number(document.getElementById('pItemUp').value) || 0));
      const refine = Math.max(0, Math.min(99, Number(document.getElementById('pItemRef').value) || 0));
      const ampType = Number(document.getElementById('pItemAmpType').value) || 0;
      const ampVal = Number(document.getElementById('pItemAmpVal').value) || 0;
      if (ampVal > 0 && ampType === 0) return toast('设置增幅数值时请选择增幅属性', false);
      const amp = (ampType > 0 && ampVal > 0) ? `amp:${ampType}:${ampVal}` : null;
      const qualStr = document.getElementById('pItemQual').value;
      const bindMode = document.getElementById('pItemBind').value;
      const entry = {
        itemId, count, upgrade, refine, amp,
        quality: qualStr ? Number(qualStr) : null,
        unseal: bindMode === 'unseal' ? true : null,
        clearPeriod: bindMode === 'forever' ? true : null,
        name: state.pickedItem?.id === itemId ? state.pickedItem.name : (state.editingBasketIdx >= 0 ? state.mailBasket[state.editingBasketIdx].name : `物品 #${itemId}`)
      };
      if (state.editingBasketIdx >= 0) { state.mailBasket[state.editingBasketIdx] = entry; state.editingBasketIdx = -1; }
      else state.mailBasket.push(entry);
      renderAccountsPage(box);
    };
    body.querySelectorAll('[data-ed-basket]').forEach(b => {
      b.onclick = () => {
        const idx = Number(b.dataset.edBasket);
        const it = state.mailBasket[idx];
        state.editingBasketIdx = idx;
        state.pickedItem = { id: it.itemId, name: it.name || `物品 #${it.itemId}` };
        renderAccountsPage(box);
        document.getElementById('pItemId').value = it.itemId;
        document.getElementById('pItemQty').value = it.count;
        document.getElementById('pItemUp').value = it.upgrade || 0;
        document.getElementById('pItemRef').value = it.refine || 0;
        if (it.amp && it.amp.startsWith('amp:')) {
          const [, at, av] = it.amp.split(':');
          document.getElementById('pItemAmpType').value = at;
          document.getElementById('pItemAmpVal').value = av;
        }
        if (it.quality) document.getElementById('pItemQual').value = String(it.quality);
      };
    });
    body.querySelectorAll('[data-rm-basket]').forEach(b => { b.onclick = () => { state.mailBasket.splice(Number(b.dataset.rmBasket), 1); state.editingBasketIdx = -1; renderAccountsPage(box); }; });
    document.getElementById('btnClearBasket').onclick = () => { state.mailBasket = []; state.editingBasketIdx = -1; renderAccountsPage(box); };
    document.getElementById('inpMailTitle').oninput = e => { state.mailTitle = e.target.value; };
    document.getElementById('inpMailBody').oninput = e => { state.mailBody = e.target.value; };
    document.getElementById('inpMailGold').oninput = e => { state.mailGold = Number(e.target.value) || 0; };

    const sendBatchMail = async onlineOnly => {
      const targets = Array.from(state.selectedChars.values());
      if (!onlineOnly && targets.length === 0) return toast('请先在右侧角色列表勾选至少 1 个目标角色', false);
      if (onlineOnly && !confirm(`确认向当前全部在线玩家发送邮件（金币 ${state.mailGold} + 附件 ${state.mailBasket.length} 项）？`)) return;
      const r = await api('/api/admin/mail/batch', {
        method: 'POST',
        body: JSON.stringify({ targets, onlineOnly, title: state.mailTitle, body: state.mailBody, gold: state.mailGold, items: state.mailBasket })
      });
      toast(r?.message || r?.error || '完成', !!r?.ok);
      logOp(`发邮件(${onlineOnly ? '全服在线' : targets.length + '人'}): ${r?.message || r?.error}`);
    };
    document.getElementById('btnSendSelected').onclick = () => sendBatchMail(false);
    document.getElementById('btnSendOnline').onclick = () => sendBatchMail(true);

    document.getElementById('btnSaveTpl').onclick = async () => {
      const name = prompt('输入邮件模板名称（1–80 字）：', state.mailTitle || '常用礼包');
      if (!name) return;
      const r = await api('/api/admin/mail-templates', {
        method: 'POST',
        body: JSON.stringify({ name, title: state.mailTitle, body: state.mailBody, gold: state.mailGold, items: state.mailBasket })
      });
      toast(r?.ok ? `已保存模板「${name}」` : '保存失败', !!r?.ok);
    };
    document.getElementById('btnLoadTpl').onclick = async () => {
      const r = await api('/api/admin/mail-templates');
      const list = r?.templates || [];
      openModal('载入邮件模板', list.length === 0 ? '<div class="card-hint">暂无已保存的邮件模板</div>' : list.map((t, i) => `
        <div class="activity-card" data-load-tpl="${i}">
          <strong>${esc(t.name)}</strong> <span class="card-hint mono">金币 ${t.gold} · ${JSON.parse(t.itemsJson || '[]').length} 附件</span>
          <div class="card-hint" style="margin-top:3px;">${esc(t.title)} — ${esc(t.body)}</div>
        </div>
      `).join(''), null, '关闭');
      document.querySelectorAll('[data-load-tpl]').forEach(el => {
        el.onclick = () => {
          const t = list[Number(el.dataset.loadTpl)];
          state.mailTitle = t.title; state.mailBody = t.body; state.mailGold = t.gold;
          try { state.mailBasket = JSON.parse(t.itemsJson || '[]'); } catch { state.mailBasket = []; }
          closeModal();
          renderAccountsPage(box);
          toast(`已载入模板「${t.name}」`, true);
        };
      });
    };
    document.getElementById('btnCopyLog').onclick = () => {
      navigator.clipboard?.writeText(state.sessionLogs.join('\n'));
      toast('已复制会话操作流', true);
    };
  }

  function renderItemSearchRows() {
    if (!state.itemResults.length) return `<div style="padding:20px;text-align:center;color:var(--text-3);">输入物品名或 ID，按回车读取服务端 PVF。</div>`;
    return state.itemResults.map((it, idx) => `
      <div class="item-row ${state.pickedItem?.id === it.id ? 'active' : ''}" data-item-idx="${idx}">
        <img class="item-icon" src="/api/admin/catalog/icon/${it.id}" onerror="this.style.visibility='hidden'" />
        <div class="item-name" title="${esc(it.name)}">${esc(it.name)}</div>
        <div class="item-id">#${it.id}</div>
      </div>
    `).join('');
  }

  // =========================================================================
  // Command Palette (Ctrl+K)
  // =========================================================================
  function buildCmdEntries() {
    const entries = Object.entries(PAGE_TITLES).map(([id, title]) => ({
      label: title, cat: '主模块', run: () => { state.page = id; renderCurrentPage(); }
    }));
    entries.push({ label: '玩家离线托管', cat: '账号管理', run: () => { state.page = 'accounts'; state.acctSubTab = 'hosting'; renderCurrentPage(); } });
    (window.GM_SETTINGS_PANELS || []).forEach(p => {
      entries.push({
        label: `全服设置 · ${p.label}`, cat: '16 项设置',
        run: () => { state.page = 'settings'; state.settingsSub = p.id; state.settingsSubTab = null; renderCurrentPage(); }
      });
    });
    entries.push(
      { label: '切换深色 / 浅色主题', cat: '快捷操作', run: () => document.getElementById('btnTheme').click() },
      { label: '打开服务器管理中心 (/console)', cat: '快捷操作', run: () => { location.href = '/console'; } }
    );
    return entries;
  }
  function openCmdPalette() {
    document.getElementById('cmdMask').classList.add('show');
    const inp = document.getElementById('cmdInput');
    inp.value = '';
    inp.focus();
    renderCmdList('');
  }
  function closeCmdPalette() { document.getElementById('cmdMask').classList.remove('show'); }
  function renderCmdList(q) {
    const ql = q.trim().toLowerCase();
    const list = buildCmdEntries().filter(x => !ql || x.label.toLowerCase().includes(ql) || x.cat.toLowerCase().includes(ql));
    const el = document.getElementById('cmdList');
    el.innerHTML = list.length === 0 ? `<div style="padding:14px;text-align:center;color:var(--text-3);">无匹配项</div>` :
      list.map((it, i) => `<button class="cmd-item ${i === 0 ? 'active' : ''}" data-cmd-i="${i}"><span>${esc(it.label)}</span><span class="cmd-cat">${esc(it.cat)}</span></button>`).join('');
    el.querySelectorAll('[data-cmd-i]').forEach(b => {
      b.onclick = () => { closeCmdPalette(); list[Number(b.dataset.cmdI)].run(); };
    });
  }

  // =========================================================================
  // Shell Routing & Lifecycle
  // =========================================================================
  async function renderCurrentPage() {
    document.getElementById('crumbTitle').textContent = PAGE_TITLES[state.page] || state.page;
    document.querySelectorAll('#mainNav .nav-item').forEach(el => el.classList.toggle('active', el.dataset.page === state.page));
    const box = document.getElementById('pageContainer');
    if (state.page === 'accounts') await renderAccountsPage(box);
    else if (state.page === 'mail') await window.renderMailModule(box, gm);
    else if (state.page === 'activities') await window.renderActivitiesModule(box, gm);
    else if (state.page === 'settings') await window.renderSettingsModule(box, gm);
    else if (state.page === 'audit_clear') await window.renderDungeonAuditModule(box, gm);
    else if (state.page === 'cdk') await window.renderCdkModule(box, gm);
    else if (state.page === 'oplog') await window.renderOpLogModule(box, gm);
  }

  async function refreshHealth() {
    const ov = await api('/api/admin/overview');
    const dot = document.getElementById('connDot');
    const txt = document.getElementById('connText');
    const pill = document.getElementById('liveOnlinePill');
    if (ov?.serverName) document.getElementById('sbServerName').textContent = ov.serverName;
    if (ov && ov.gameReachable) {
      const online = ov.gameStatus?.online ?? 0;
      dot.className = 'status-dot green';
      txt.textContent = '服务端连接正常';
      pill.textContent = `在线 ${online}`;
    } else {
      dot.className = 'status-dot red';
      txt.textContent = 'DfoServer 未连接';
      pill.textContent = '离线';
    }
  }

  function showLogin() {
    document.getElementById('loginOrigin').textContent = location.origin;
    document.getElementById('loginMask').classList.remove('hidden');
    document.getElementById('appShell').classList.add('hidden');
  }

  function showApp(username) {
    state.username = username || 'admin';
    document.getElementById('connMeta').textContent = `服主管理员 · ${state.username}`;
    document.getElementById('endpointBadge').textContent = location.host;
    document.getElementById('loginMask').classList.add('hidden');
    document.getElementById('appShell').classList.remove('hidden');
    refreshHealth();
    renderCurrentPage();
  }

  // Event Wiring
  document.querySelectorAll('#mainNav .nav-item').forEach(el => {
    el.onclick = () => { state.page = el.dataset.page; renderCurrentPage(); };
  });
  document.querySelectorAll('#loginModeTabs .login-tab').forEach(t => {
    t.onclick = () => {
      state.loginMode = t.dataset.lmode;
      document.querySelectorAll('#loginModeTabs .login-tab').forEach(x => x.classList.toggle('active', x === t));
      document.getElementById('loginPwdPane').classList.toggle('hidden', state.loginMode !== 'password');
      document.getElementById('loginPairPane').classList.toggle('hidden', state.loginMode !== 'pairing');
      document.getElementById('loginError').textContent = '';
    };
  });
  document.getElementById('btnOpenCmd').onclick = openCmdPalette;
  document.getElementById('cmdMask').onclick = e => { if (e.target.id === 'cmdMask') closeCmdPalette(); };
  document.getElementById('cmdInput').oninput = e => renderCmdList(e.target.value);
  document.getElementById('cmdInput').onkeydown = e => { if (e.key === 'Enter') document.querySelector('#cmdList .cmd-item')?.click(); };
  document.getElementById('modalClose').onclick = closeModal;
  document.getElementById('modalMask').onclick = e => { if (e.target.id === 'modalMask') closeModal(); };
  document.getElementById('drawerClose').onclick = closeDrawer;
  document.getElementById('drawerMask').onclick = e => { if (e.target.id === 'drawerMask') closeDrawer(); };
  document.getElementById('btnGlobalRefresh').onclick = () => { refreshHealth(); renderCurrentPage(); toast('已刷新', true); };
  document.getElementById('btnTheme').onclick = () => {
    const isLight = document.body.classList.toggle('theme-light');
    document.getElementById('themeLabel').textContent = isLight ? '深色' : '浅色';
  };
  document.getElementById('btnLogout').onclick = async () => { await api('/api/admin/logout', { method: 'POST' }); showLogin(); };

  const doLogin = async () => {
    document.getElementById('loginError').textContent = '';
    let r;
    if (state.loginMode === 'pairing') {
      const pairingCode = document.getElementById('loginPairCode').value.trim();
      r = await api('/api/admin/pair-login', { method: 'POST', body: JSON.stringify({ pairingCode }) });
    } else {
      const username = document.getElementById('loginUser').value.trim();
      const password = document.getElementById('loginPass').value;
      r = await api('/api/admin/login', { method: 'POST', body: JSON.stringify({ username, password }) });
    }
    if (r?.ok) showApp(r.username);
    else document.getElementById('loginError').textContent = r?.error || '登录失败';
  };
  document.getElementById('btnLogin').onclick = doLogin;
  document.getElementById('loginPass').onkeydown = e => { if (e.key === 'Enter') doLogin(); };
  document.getElementById('loginPairCode').onkeydown = e => { if (e.key === 'Enter') doLogin(); };

  // Boot
  (async () => {
    const me = await api('/api/admin/me');
    if (me?.ok) showApp(me.username);
    else showLogin();
  })();
})();
