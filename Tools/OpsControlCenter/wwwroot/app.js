const $ = id => document.getElementById(id);
let toastTimer = null;
let opsRulesRev = 0;
let opsRulesPreset90 = null;
let opsRulesCurrent = null;
let nativeDropRev = 0;
let nativeAiRev = 0;
let cachedAccounts = [];

function toast(msg, isErr = false) {
  const el = $('toast');
  el.textContent = msg;
  el.style.borderColor = isErr ? '#ef4444' : '#3b82f6';
  el.classList.remove('hidden');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.add('hidden'), 3600);
}

async function api(url, opts = {}) {
  const res = await fetch(url, {
    headers: { 'Content-Type': 'application/json', ...(opts.headers || {}) },
    ...opts
  });
  if (res.status === 401 && !url.includes('/login')) {
    showLogin();
    throw new Error('会话已过期，请重新登录');
  }
  const text = await res.text();
  try { return JSON.parse(text); } catch { return { ok: res.ok, raw: text }; }
}

function fmtBytes(b) {
  if (!b && b !== 0) return '-';
  if (b > 1048576) return (b / 1048576).toFixed(1) + ' MB';
  if (b > 1024) return (b / 1024).toFixed(1) + ' KB';
  return b + ' B';
}
function fmtTime(sec) {
  if (!sec) return '-';
  return new Date(sec * 1000).toLocaleString('zh-CN');
}

function showLogin() {
  $('loginView').classList.remove('hidden');
  $('appView').classList.add('hidden');
}
function showApp(user) {
  $('loginView').classList.add('hidden');
  $('appView').classList.remove('hidden');
  $('adminUserLabel').textContent = user;
  loadOverview();
  loadSettings();
  loadBackups();
  loadLogs();
}

// =========================================================================
// Auth & Navigation
// =========================================================================
$('btnLogin').onclick = async () => {
  $('loginErr').textContent = '';
  const r = await api('/api/admin/login', {
    method: 'POST',
    body: JSON.stringify({ username: $('loginUser').value, password: $('loginPass').value })
  });
  if (!r.ok) { $('loginErr').textContent = r.error || '登录失败'; return; }
  showApp(r.username);
};
$('loginPass').addEventListener('keydown', e => { if (e.key === 'Enter') $('btnLogin').click(); });

$('btnLogout').onclick = async () => {
  await api('/api/admin/logout', { method: 'POST' });
  showLogin();
};

document.querySelectorAll('.nav-btn').forEach(btn => {
  btn.onclick = () => {
    document.querySelectorAll('.nav-btn').forEach(b => b.classList.remove('active'));
    document.querySelectorAll('.tab-panel').forEach(p => p.classList.add('hidden'));
    btn.classList.add('active');
    const tab = btn.dataset.tab;
    $('tab-' + tab).classList.remove('hidden');
    if (tab === 'overview') { loadOverview(); loadBackups(); loadLogs(); }
    if (tab === 'online') { loadOnline(); loadNotices(); }
    if (tab === 'accounts') { loadAccounts(); loadPrivilege(); loadBans(); }
    if (tab === 'gm') { loadGmAccounts(); searchCatalog(); }
    if (tab === 'opsrules') { loadOpsRules(); }
    if (tab === 'nativecfg') { loadNativeConfigs(); }
    if (tab === 'cdks') { loadCdks(); }
    if (tab === 'invites') { loadRegisterPolicy(); loadInvites(); }
    if (tab === 'abyss') { loadAbyss(); }
    if (tab === 'updates') { loadUpdates(); loadAudit(); }
  };
});

// =========================================================================
// 1. Overview, Process, Logs, Settings, Backups
// =========================================================================
async function loadOverview() {
  const r = await api('/api/admin/overview');
  if (!r.ok) return;
  $('brandTitle').textContent = r.serverName || '轮回 95融合服';
  $('ovStatus').innerHTML = r.gameReachable
    ? '<span class="badge badge-ok">运行中</span>'
    : '<span class="badge badge-err">未运行</span>';
  $('ovOnline').textContent = r.gameStatus?.online ?? 0;
  const mem = r.gameStatus?.memoryBytes ?? r.process?.memoryBytes;
  const pid = r.gameStatus?.pid ?? r.process?.pid;
  $('ovMem').textContent = pid ? `${fmtBytes(mem)} / PID ${pid}` : '-';
  $('ovBackup').textContent = `${r.backupCount} 份 / ${r.updateFiles} 个补丁`;
}

async function procAction(act) {
  const r = await api('/api/admin/process/' + act, { method: 'POST' });
  toast(r.message || (r.ok ? '成功' : '失败'), !r.ok);
  setTimeout(() => { loadOverview(); loadLogs(); }, 1200);
}
$('btnStartSrv').onclick = () => procAction('start');
$('btnStopSrv').onclick = () => { if (confirm('确认优雅停服（会安全落盘所有在线玩家存档）？')) procAction('stop'); };
$('btnRestartSrv').onclick = () => { if (confirm('确认优雅重启游戏服务端？')) procAction('restart'); };
$('btnRefreshOverview').onclick = () => { loadOverview(); loadBackups(); loadLogs(); };

async function loadLogs() {
  const q = encodeURIComponent($('logFilter').value.trim());
  const src = $('logSource').value;
  const r = await api(`/api/admin/logs?limit=250&source=${src}&q=${q}`);
  if (r.ok) {
    $('logBox').textContent = (r.lines || []).join('\n') || '（暂无日志输出）';
    $('logBox').scrollTop = $('logBox').scrollHeight;
  }
}
$('btnLoadLogs').onclick = loadLogs;

async function loadBackups() {
  const r = await api('/api/admin/backups');
  if (!r.ok) return;
  $('backupBody').innerHTML = (r.backups || []).map(b =>
    `<tr><td class="mono">${b.name}</td><td>${fmtBytes(b.bytes)}</td><td>${new Date(b.createdAt).toLocaleString('zh-CN')}</td></tr>`
  ).join('') || '<tr><td colspan="3" style="color:var(--muted)">暂无备份记录</td></tr>';
}
$('btnBackupNow').onclick = async () => {
  const r = await api('/api/admin/backups/now', { method: 'POST' });
  toast(r.message || '完成', !r.ok);
  loadBackups(); loadOverview();
};

async function loadSettings() {
  const r = await api('/api/admin/settings');
  if (!r.ok) return;
  const o = r.options;
  $('cfgServerName').value = o.serverName || '';
  $('cfgPublicIp').value = o.publicGameIp || '127.0.0.1';
  $('cfgChannelPort').value = o.channelPort ?? 23100;
  $('cfgGamePort').value = o.gamePort ?? 23101;
  $('cfgGmWebPort').value = o.gmWebPort ?? 23103;
  $('cfgMaxConn').value = o.maxGameConnections ?? 512;
  $('cfgMinClear').value = o.minClearMs ?? 3000;
  $('cfgFastAction').value = o.fastClearAction || 'Audit';
  $('cfgExe').value = o.dfoServerExecutable || '';
  $('cfgPvf').value = o.pvfPath || '';
  $('cfgDataDir').value = o.gameDataDir || '';
  $('cfgCatDb').value = o.catalogDbPath || '';
  $('cfgIconIdx').value = o.iconIndexPath || '';
  $('cfgIconPack').value = o.iconsPackPath || '';
  $('cfgUpdDir').value = o.clientUpdateDir || '';
}
$('btnSaveSettings').onclick = async () => {
  const prev = (await api('/api/admin/settings')).options;
  Object.assign(prev, {
    serverName: $('cfgServerName').value.trim(),
    publicGameIp: $('cfgPublicIp').value.trim(),
    channelPort: +$('cfgChannelPort').value,
    gamePort: +$('cfgGamePort').value,
    gmWebPort: +$('cfgGmWebPort').value,
    maxGameConnections: +$('cfgMaxConn').value,
    minClearMs: +$('cfgMinClear').value,
    fastClearAction: $('cfgFastAction').value,
    dfoServerExecutable: $('cfgExe').value.trim(),
    pvfPath: $('cfgPvf').value.trim(),
    gameDataDir: $('cfgDataDir').value.trim(),
    catalogDbPath: $('cfgCatDb').value.trim(),
    iconIndexPath: $('cfgIconIdx').value.trim(),
    iconsPackPath: $('cfgIconPack').value.trim(),
    clientUpdateDir: $('cfgUpdDir').value.trim()
  });
  const r = await api('/api/admin/settings', { method: 'POST', body: JSON.stringify(prev) });
  toast(r.ok ? '托管配置已保存' : '保存失败', !r.ok);
};

// =========================================================================
// 2. Online & Broadcast & Launcher Notices
// =========================================================================
async function loadOnline() {
  const rows = await api('/api/admin/gm/online');
  if (!Array.isArray(rows)) { $('onlineBody').innerHTML = '<tr><td colspan="6">游戏服务端未运行</td></tr>'; return; }
  $('onlineBody').innerHTML = rows.map(p => `<tr>
    <td>${p.account}</td><td>${p.name}</td><td>${p.characterId}</td><td>${p.phase}</td><td>${p.state}</td>
    <td>
      <button class="sm warn" onclick="kickChar('${p.account}','${p.name}')">强制小退</button>
      <button class="sm danger" onclick="discAcc('${p.account}')">踢下线</button>
    </td></tr>`).join('') || '<tr><td colspan="6" style="color:var(--muted)">当前无在线角色</td></tr>';
}
window.kickChar = async (account, name) => {
  const r = await api('/api/admin/gm/kick', { method: 'POST', body: JSON.stringify({ account, name, confirm: true }) });
  toast(r.ok ? '已让角色返回选角' : (r.error || '失败'), !r.ok); loadOnline();
};
window.discAcc = async (account) => {
  const r = await api('/api/admin/gm/disconnect', { method: 'POST', body: JSON.stringify({ account, confirm: true }) });
  toast(r.ok ? '已断开该账号连接' : (r.error || '失败'), !r.ok); loadOnline();
};
$('btnRefreshOnline').onclick = loadOnline;

$('btnBroadcast').onclick = async () => {
  const r = await api('/api/admin/gm/broadcast', {
    method: 'POST',
    body: JSON.stringify({ target: $('bcTarget').value.trim() || 'all', message: $('bcMsg').value.trim(), confirm: true })
  });
  toast(r.ok ? '全服公告已推送' : (r.error || '推送失败'), !r.ok);
};

async function loadNotices() {
  const r = await api('/api/admin/notices');
  if (!r.ok) return;
  $('noticesBody').innerHTML = (r.notices || []).map(n => `<tr>
    <td>${n.id}</td><td>${n.title}</td><td>${n.content}</td><td>${n.pinned ? '是' : '否'}</td>
    <td><button class="sm danger" onclick="delNotice(${n.id})">删除</button></td></tr>`).join('');
}
$('btnAddNotice').onclick = async () => {
  const r = await api('/api/admin/notices', {
    method: 'POST',
    body: JSON.stringify({ title: $('noticeTitle').value, content: $('noticeContent').value, pinned: $('noticePinned').checked })
  });
  toast(r.ok ? '已发布登录器公告' : '发布失败', !r.ok);
  $('noticeTitle').value = ''; $('noticeContent').value = ''; loadNotices();
};
window.delNotice = async (id) => {
  await api('/api/admin/notices/' + id, { method: 'DELETE' });
  loadNotices();
};

// =========================================================================
// 3. Accounts, Privilege Card, Bans
// =========================================================================
async function loadAccounts() {
  const rows = await api('/api/admin/gm/accounts');
  if (!Array.isArray(rows)) { $('accountsBody').innerHTML = '<tr><td colspan="4">服务端未运行</td></tr>'; return; }
  cachedAccounts = rows;
  renderAccounts();
}
function renderAccounts() {
  const q = $('accSearch').value.trim().toLowerCase();
  const list = cachedAccounts.filter(a => !q || a.account.toLowerCase().includes(q));
  $('accountsBody').innerHTML = list.map(a => `<tr>
    <td class="mono">${a.account}</td><td>${a.characters}</td>
    <td>${a.disabled ? '<span class="badge badge-err">已禁用</span>' : '<span class="badge badge-ok">正常</span>'}</td>
    <td>
      <button class="sm secondary" onclick="toggleAcc('${a.account}',${!a.disabled},${a.revision})">${a.disabled ? '解禁' : '禁用'}</button>
      <button class="sm secondary" onclick="resetAccPwd('${a.account}',${a.revision})">改密</button>
    </td></tr>`).join('') || '<tr><td colspan="4">无匹配账号</td></tr>';
}
$('accSearch').oninput = renderAccounts;
$('btnRefreshAccounts').onclick = () => { loadAccounts(); loadPrivilege(); loadBans(); };

$('btnCreateAcc').onclick = async () => {
  const r = await api('/api/admin/gm/accounts/register', {
    method: 'POST',
    body: JSON.stringify({ account: $('newAccName').value.trim(), password: $('newAccPwd').value, revision: 0, confirm: true })
  });
  toast(r.ok ? '账号创建成功' : (r.error || '创建失败'), !r.ok);
  $('newAccName').value = ''; $('newAccPwd').value = ''; loadAccounts();
};
window.toggleAcc = async (account, disabled, revision) => {
  const r = await api('/api/admin/gm/accounts/status', { method: 'POST', body: JSON.stringify({ account, disabled, revision, confirm: true }) });
  toast(r.ok ? '账号状态已更新' : (r.error || '失败'), !r.ok); loadAccounts();
};
window.resetAccPwd = async (account, revision) => {
  const pwd = prompt(`为账号 ${account} 设置新密码（至少6位）：`);
  if (!pwd) return;
  const r = await api('/api/admin/gm/accounts/password', { method: 'POST', body: JSON.stringify({ account, password: pwd, revision, confirm: true }) });
  toast(r.ok ? '密码已重置' : (r.error || '失败'), !r.ok); loadAccounts();
};

async function loadPrivilege() {
  const r = await api('/api/admin/privilege');
  if (!r.ok) return;
  $('privBody').innerHTML = (r.accounts || []).map(p => `<tr>
    <td class="mono">${p.account}</td><td>${p.expiresAt ? fmtTime(p.expiresAt) : '永久'}</td><td>${p.note || '-'}</td>
    <td><button class="sm danger" onclick="revokePriv('${p.account}')">收回</button></td></tr>`).join('') || '<tr><td colspan="4" style="color:var(--muted)">暂无特权账号</td></tr>';
}
$('btnGrantPriv').onclick = async () => {
  const days = $('privDays').value ? +$('privDays').value : null;
  const r = await api('/api/admin/privilege/grant', { method: 'POST', body: JSON.stringify({ account: $('privAcc').value.trim(), days, note: $('privNote').value.trim() }) });
  toast(r.ok ? '特权卡已开通' : '失败', !r.ok); loadPrivilege();
};
window.revokePriv = async (account) => {
  await api('/api/admin/privilege/revoke', { method: 'POST', body: JSON.stringify({ account }) });
  loadPrivilege();
};

async function loadBans() {
  const r = await api('/api/admin/bans');
  if (!r.ok) return;
  $('bansBody').innerHTML = (r.bans || []).map(b => `<tr>
    <td>${b.targetType}</td><td class="mono">${b.targetValue}</td><td>${b.reason || '-'}</td>
    <td>${b.revokedAt ? '已解封' : '<span class="badge badge-err">封禁中</span>'}</td>
    <td>${b.revokedAt ? '' : `<button class="sm secondary" onclick="revokeBan(${b.id})">解封</button>`}</td></tr>`).join('');
}
$('btnAddBan').onclick = async () => {
  const hrs = $('banHours').value ? +$('banHours').value : null;
  const r = await api('/api/admin/bans', { method: 'POST', body: JSON.stringify({ targetType: $('banType').value, targetValue: $('banTarget').value.trim(), reason: $('banReason').value.trim(), durationHours: hrs }) });
  toast(r.ok ? '已加入封禁名单' : '失败', !r.ok); loadBans();
};
window.revokeBan = async (id) => {
  await api(`/api/admin/bans/${id}/revoke`, { method: 'POST' });
  loadBans();
};

// =========================================================================
// 4. GM Character & Icon Catalog Mailer
// =========================================================================
const quickItems = [
  [840266003, '1000代币券'], [840266006, '1万代币券'], [840264999, '异界徽章自选盒'],
  [10009990, '徽章提取器'], [10010001, '神器装扮调整箱'], [840265000, '新手高级装扮盒'],
  [900000030, '30天黑钻卡'], [3326, '深渊邀请函'], [2682582, '深渊通行证']
];
$('quickFusionBtns').innerHTML = quickItems.map(([id, label]) =>
  `<button class="sm secondary" onclick="$('sendItemId').value=${id};toast('已选中 ${label} (${id})')">${label}</button>`
).join('');

async function loadGmAccounts() {
  const rows = await api('/api/admin/gm/accounts');
  if (!Array.isArray(rows)) return;
  $('gmAccSel').innerHTML = rows.map(a => `<option value="${a.account}">${a.account} (${a.characters}角)</option>`).join('');
  if (rows.length) await loadGmChars();
}
async function loadGmChars() {
  const acc = $('gmAccSel').value;
  if (!acc) return;
  const rows = await api(`/api/admin/gm/accounts/${encodeURIComponent(acc)}/characters`);
  if (!Array.isArray(rows)) { $('gmCharSel').innerHTML = ''; return; }
  $('gmCharSel').innerHTML = rows.map(c => `<option value="${c.name}">${c.name} (Lv.${c.level} / ${c.gold}G)</option>`).join('');
  if (rows.length) loadCharDetail();
}
$('gmAccSel').onchange = loadGmChars;
$('gmCharSel').onchange = loadCharDetail;
$('btnLoadChar').onclick = loadCharDetail;

async function loadCharDetail() {
  const acc = $('gmAccSel').value, name = $('gmCharSel').value;
  if (!acc || !name) return;
  const [sum, wal] = await Promise.all([
    api(`/api/admin/gm/characters/${encodeURIComponent(acc)}/${encodeURIComponent(name)}/summary`),
    api(`/api/admin/gm/characters/${encodeURIComponent(acc)}/${encodeURIComponent(name)}/wallet`)
  ]);
  $('charDetailBox').textContent = JSON.stringify({ summary: sum.data, wallet: wal.data }, null, 2);
}

function gmTarget() {
  const account = $('gmAccSel').value, name = $('gmCharSel').value;
  if (!account || !name) { toast('请先选择目标账号与角色', true); return null; }
  return { account, name };
}

$('btnSetLevel').onclick = async () => {
  const t = gmTarget(); if (!t) return;
  const r = await api('/api/admin/gm/level', { method: 'POST', body: JSON.stringify({ ...t, level: +$('gmLevel').value, confirm: true }) });
  toast(r.ok ? '等级修改成功' : (r.error || '失败'), !r.ok); loadGmChars();
};
$('btnMailGold').onclick = async () => {
  const t = gmTarget(); if (!t) return;
  const r = await api('/api/admin/gm/mail/gold', { method: 'POST', body: JSON.stringify({ ...t, gold: +$('gmGold').value, text: 'GM发放金币', confirm: true }) });
  toast(r.ok ? '金币邮件已发送' : (r.error || '失败'), !r.ok);
};
$('btnAddCur').onclick = async () => {
  const t = gmTarget(); if (!t) return;
  const r = await api('/api/admin/gm/currency', { method: 'POST', body: JSON.stringify({ ...t, key: $('gmCurKey').value, op: 'add', amount: +$('gmCurAmt').value, confirm: true }) });
  toast(r.ok ? '货币发放成功' : (r.error || '失败'), !r.ok); loadCharDetail();
};
$('btnSetBd').onclick = async () => {
  const t = gmTarget(); if (!t) return;
  const r = await api('/api/admin/gm/black-diamond', { method: 'POST', body: JSON.stringify({ ...t, days: +$('gmBdDays').value, confirm: true }) });
  toast(r.ok ? '黑钻已生效' : (r.error || '失败'), !r.ok); loadCharDetail();
};
$('btnResetLimits').onclick = async () => {
  const t = gmTarget(); if (!t) return;
  await api('/api/admin/gm/weekly-entry-reset', { method: 'POST', body: JSON.stringify({ account: t.account, confirm: true }) });
  await api('/api/admin/gm/dungeon-limit-reset', { method: 'POST', body: JSON.stringify({ account: t.account, confirm: true }) });
  await api('/api/admin/gm/fatigue-battery-fill', { method: 'POST', body: JSON.stringify({ account: t.account, confirm: true }) });
  toast('已重置该账号周常/副本/疲劳蓄电池');
};

async function searchCatalog() {
  const q = encodeURIComponent($('catQ').value.trim());
  const kind = encodeURIComponent($('catKind').value);
  const r = await api(`/api/admin/catalog/search?q=${q}&kind=${kind}&pageSize=48`);
  if (!r.ok) return;
  $('catResults').innerHTML = (r.items || []).map(it => `
    <div class="item-tile" onclick="$('sendItemId').value=${it.id};toast('选中 ${it.name} (${it.id})')">
      <img class="item-icon" src="/api/admin/catalog/icon/${it.id}" onerror="this.style.opacity=0.2" />
      <div style="overflow:hidden">
        <div style="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${it.name}</div>
        <div style="font-size:11px;color:var(--muted)">ID: ${it.id} · ${it.kind} · ${it.rarity}</div>
      </div>
    </div>`).join('') || '<div style="color:var(--muted)">未找到匹配物品</div>';
}
$('btnSearchCat').onclick = searchCatalog;
$('catQ').addEventListener('keydown', e => { if (e.key === 'Enter') searchCatalog(); });

async function sendItem(direct) {
  const t = gmTarget(); if (!t) return;
  const payload = {
    ...t,
    itemId: +$('sendItemId').value,
    count: +$('sendCount').value,
    upgrade: +$('sendUp').value,
    refine: +$('sendRef').value,
    quality: +$('sendQual').value,
    amp: $('sendAmp').value.trim() || null,
    returnFirst: direct ? true : undefined,
    confirm: true
  };
  const r = await api(direct ? '/api/admin/gm/direct/item' : '/api/admin/gm/mail/item', { method: 'POST', body: JSON.stringify(payload) });
  toast(r.ok ? (direct ? '已直接放入背包' : '物品邮件已发往邮箱') : (r.error || '发放失败'), !r.ok);
}
$('btnSendMailItem').onclick = () => sendItem(false);
$('btnSendDirectItem').onclick = () => sendItem(true);

// =========================================================================
// 5. 90 Fusion Ops Rules
// =========================================================================
function fillOpsRulesForm(cfg) {
  opsRulesCurrent = JSON.parse(JSON.stringify(cfg));
  const s = cfg.serverSettings || {};
  $('orSrvName').value = s.serverName ?? '轮回';
  $('orNormFp').value = s.normalFatigueLimit ?? 156;
  $('orBdFp').value = s.blackDiamondFatigueLimit ?? 188;
  $('orMobDmg').value = s.monsterDamagePercent ?? 100;
  $('orHellPct').value = s.hellEquipmentCountPercent ?? 100;
  $('orEpicCeraOn').checked = !!s.epicCeraRewardEnabled;
  $('orEpicCur').value = s.epicRewardCurrency || 'cera';
  $('orEpicTiers').value = (s.epicCeraRewards || [50,55,60,65,70,75,80]).join(',');
  $('orAutoGuild').checked = !!s.autoGuildEnabled;
  $('orAutoGuildId').value = s.autoGuildId ?? 1;
  $('orNoGuildLeave').checked = !!s.guildLeaveDisabled;
  $('orNpcAvatar').checked = !!s.npcAvatarSell;
  $('orNpcPet').checked = !!s.npcPetSell;

  const ef = cfg.enchanterFee || {};
  $('orEncFeeOn').checked = !!ef.enabled;
  $('orEncGold').value = ef.goldPerExp ?? 28117;
  $('orEncMax').value = ef.maxExp ?? 1195;

  const ex = cfg.emblemExtractor || {};
  $('orExtOn').checked = !!ex.enabled;
  $('orExtId').value = ex.extractorItemId ?? 10009990;

  const inh = cfg.equipmentInheritance || {};
  $('orInhOn').checked = !!inh.enabled;
  $('orInhMat').value = inh.materialId ?? 2675334;
  $('orInhCnt').value = inh.materialCount ?? 1;

  const pc = cfg.privilegeCard || {};
  $('orPrivOn').checked = !!pc.enabled;
  $('orPrivGoldPct').value = pc.goldDropPercent ?? 150;
  $('orPrivHellPct').value = pc.hellEpicPercent ?? 100;
  $('orPrivDailyGold').value = pc.dailyGold ?? 5000000;
  $('orPrivDailyCera').value = pc.dailyCera ?? 5000;
  $('orPrivItemsJson').value = JSON.stringify(pc.dailyRewards || []);

  const rr = cfg.raidRules || {};
  $('orRaidBonusOn').checked = !!rr.phase2BonusEnabled;
  $('orRaidBonusItem').value = rr.phase2BonusItemId ?? 840266003;
  $('orRaidMode').value = rr.countMode || 'entry';
  $('orRawJson').value = JSON.stringify(cfg, null, 2);
}

async function loadOpsRules() {
  const r = await api('/api/admin/gm/configurations/ops-rules');
  if (!r.ok) { toast(r.error || '服务端未运行，无法读取 ops-rules', true); return; }
  opsRulesRev = r.data.revision;
  opsRulesPreset90 = r.data.preset90Samsara;
  fillOpsRulesForm(r.data.configuration);
}
$('btnLoadOpsRules').onclick = loadOpsRules;
$('btnApply90Preset').onclick = () => {
  if (!opsRulesPreset90) { toast('请先连接服务端读取配置', true); return; }
  fillOpsRulesForm(opsRulesPreset90);
  toast('已填入 90「轮回」开服实配（请点击「保存并热生效」提交）');
};
$('btnSaveOpsRules').onclick = async () => {
  let cfg;
  try { cfg = JSON.parse($('orRawJson').value); } catch { cfg = opsRulesCurrent || {}; }
  cfg.serverSettings = {
    ...(cfg.serverSettings || {}),
    serverName: $('orSrvName').value.trim() || '轮回',
    normalFatigueLimit: +$('orNormFp').value,
    blackDiamondFatigueLimit: +$('orBdFp').value,
    monsterDamagePercent: +$('orMobDmg').value,
    hellEquipmentCountPercent: +$('orHellPct').value,
    epicCeraRewardEnabled: $('orEpicCeraOn').checked,
    epicRewardCurrency: $('orEpicCur').value,
    epicCeraRewards: $('orEpicTiers').value.split(',').map(x => +x.trim()).filter(x => !isNaN(x)),
    autoGuildEnabled: $('orAutoGuild').checked,
    autoGuildId: +$('orAutoGuildId').value,
    guildLeaveDisabled: $('orNoGuildLeave').checked,
    npcAvatarSell: $('orNpcAvatar').checked,
    npcPetSell: $('orNpcPet').checked
  };
  cfg.enchanterFee = { enabled: $('orEncFeeOn').checked, goldPerExp: +$('orEncGold').value, maxExp: +$('orEncMax').value };
  cfg.emblemExtractor = { enabled: $('orExtOn').checked, extractorItemId: +$('orExtId').value };
  cfg.equipmentInheritance = { enabled: $('orInhOn').checked, materialId: +$('orInhMat').value, materialCount: +$('orInhCnt').value };
  let dailyRewards = [];
  try { dailyRewards = JSON.parse($('orPrivItemsJson').value); } catch { toast('特权每日道具 JSON 格式错误', true); return; }
  cfg.privilegeCard = {
    ...(cfg.privilegeCard || {}),
    enabled: $('orPrivOn').checked,
    accountShared: true,
    goldDropPercent: +$('orPrivGoldPct').value,
    hellEpicPercent: +$('orPrivHellPct').value,
    dailyGold: +$('orPrivDailyGold').value,
    dailyCera: +$('orPrivDailyCera').value,
    dailyRewards
  };
  cfg.raidRules = {
    ...(cfg.raidRules || {}),
    countMode: $('orRaidMode').value,
    phase2BonusEnabled: $('orRaidBonusOn').checked,
    phase2BonusItemId: +$('orRaidBonusItem').value
  };
  const r = await api('/api/admin/gm/configurations/ops-rules', {
    method: 'POST',
    body: JSON.stringify({ expectedRevision: opsRulesRev, configuration: cfg, confirm: true })
  });
  if (!r.ok) { toast(r.error || '保存失败', true); return; }
  opsRulesRev = r.data.revision;
  fillOpsRulesForm(r.data.configuration);
  toast('90 融合运营规则已保存并实时热生效！');
};

// =========================================================================
// 6. Native 95 Configs
// =========================================================================
async function loadNativeConfigs() {
  const [drop, ai, sup] = await Promise.all([
    api('/api/admin/gm/configurations/drop-control'),
    api('/api/admin/gm/configurations/monster-ai'),
    api('/api/admin/gm/support-companions')
  ]);
  if (drop.ok) { nativeDropRev = drop.data.revision; $('nativeDropJson').value = JSON.stringify({ Enabled: drop.data.enabled, Rules: drop.data.rules }, null, 2); }
  if (ai.ok) { nativeAiRev = ai.data.revision; $('nativeAiJson').value = JSON.stringify({ Enabled: ai.data.enabled, Rules: ai.data.rules }, null, 2); }
  $('supportBox').textContent = JSON.stringify(sup, null, 2);
}
$('btnSaveDrop').onclick = async () => {
  const cfg = JSON.parse($('nativeDropJson').value);
  const r = await api('/api/admin/gm/configurations/drop-control', { method: 'POST', body: JSON.stringify({ expectedRevision: nativeDropRev, configuration: cfg, confirm: true }) });
  toast(r.ok ? '掉落倍率已生效' : (r.error || '失败'), !r.ok); if (r.ok) nativeDropRev = r.data.revision;
};
$('btnSaveAi').onclick = async () => {
  const cfg = JSON.parse($('nativeAiJson').value);
  const r = await api('/api/admin/gm/configurations/monster-ai', { method: 'POST', body: JSON.stringify({ expectedRevision: nativeAiRev, configuration: cfg, confirm: true }) });
  toast(r.ok ? '怪物 AI 已生效' : (r.error || '失败'), !r.ok); if (r.ok) nativeAiRev = r.data.revision;
};

// =========================================================================
// 7. CDKs & Word Codes
// =========================================================================
async function loadCdks() {
  const r = await api('/api/admin/cdks');
  if (!r.ok) return;
  $('cdkListBody').innerHTML = (r.campaigns || []).map(c => `<tr>
    <td>${c.id}</td><td>${c.name}</td>
    <td class="mono">${c.mode === 'word_code' ? '口令: ' + c.wordCode : '单次CDK批次'}</td>
    <td>${c.gold ? c.gold + 'G ' : ''}${c.cera ? c.cera + '点券 ' : ''}${c.tokenCera ? c.tokenCera + '代币 ' : ''}${c.itemsJson !== '[]' ? '含道具' : ''}</td>
    <td>${c.redeemedCount}</td>
    <td>${c.enabled ? '<span class="badge badge-ok">启用</span>' : '<span class="badge badge-err">停用</span>'}</td>
    <td>
      <button class="sm secondary" onclick="toggleCdk(${c.id},${c.enabled})">${c.enabled ? '停用' : '启用'}</button>
      ${c.mode === 'single_cdk' ? `<button class="sm secondary" onclick="viewCdkCodes(${c.id})">查看码</button>` : ''}
    </td></tr>`).join('');
  $('cdkRedBody').innerHTML = (r.redemptions || []).map(x => `<tr>
    <td>${fmtTime(x.createdAt)}</td><td>${x.campaignName}</td><td class="mono">${x.code}</td>
    <td>${x.account} / ${x.characterName}</td><td>${x.deliveryStatus}</td><td>${x.deliveryDetail}</td></tr>`).join('');
}
$('btnCreateCdk').onclick = async () => {
  const mode = $('cdkMode').value;
  const raw = $('cdkWordOrCnt').value.trim();
  const items = $('cdkItems').value.trim().split(',').filter(Boolean).map(p => {
    const [id, cnt] = p.split(':').map(x => +x.trim());
    return { itemId: id, count: cnt || 1 };
  }).filter(x => x.itemId > 0);
  const r = await api('/api/admin/cdks', {
    method: 'POST',
    body: JSON.stringify({
      name: $('cdkName').value.trim() || '福利活动',
      mode,
      wordCode: mode === 'word_code' ? raw : null,
      generateCount: mode === 'single_cdk' ? (+raw || 10) : 1,
      maxPerAccount: +$('cdkMaxAcc').value || 1,
      maxTotal: +$('cdkMaxTot').value || 0,
      gold: +$('cdkGold').value || 0,
      cera: +$('cdkCera').value || 0,
      tokenCera: +$('cdkToken').value || 0,
      items
    })
  });
  if (!r.ok) { toast(r.error || '创建失败', true); return; }
  $('cdkGenResult').textContent = (r.codes || []).join('\n');
  $('cdkGenResult').classList.remove('hidden');
  toast(`已生成 ${r.codes.length} 个兑换码`);
  loadCdks();
};
window.toggleCdk = async (id, curEnabled) => {
  await api(`/api/admin/cdks/${id}/toggle`, { method: 'POST', body: JSON.stringify({ disabled: curEnabled }) });
  loadCdks();
};
window.viewCdkCodes = async (id) => {
  const r = await api(`/api/admin/cdks/${id}/codes`);
  $('cdkGenResult').textContent = (r.codes || []).map(c => `${c.code}  ${c.usedByAccount ? '[已用:' + c.usedByAccount + ']' : '[可用]'}`).join('\n');
  $('cdkGenResult').classList.remove('hidden');
};

// =========================================================================
// 8. Register Policy & Invites
// =========================================================================
async function loadRegisterPolicy() {
  const r = await api('/api/admin/register-policy');
  if (!r.ok) return;
  const p = r.policy;
  $('rpMode').value = p.mode;
  $('rpMaxIp').value = p.maxPerIp;
  $('rpBonusOn').checked = p.bonusEnabled;
  $('rpBonusPts').value = p.bonusPoints;
  $('rpBonusCur').value = p.bonusCurrency;
}
$('btnSaveRegPolicy').onclick = async () => {
  const r = await api('/api/admin/register-policy', {
    method: 'POST',
    body: JSON.stringify({
      mode: $('rpMode').value, maxPerIp: +$('rpMaxIp').value,
      bonusEnabled: $('rpBonusOn').checked, bonusPoints: +$('rpBonusPts').value,
      bonusCurrency: $('rpBonusCur').value, multiOpenEnabled: false
    })
  });
  toast(r.ok ? '注册策略已保存' : '失败', !r.ok);
};

async function loadInvites() {
  const r = await api('/api/admin/invites');
  if (!r.ok) return;
  $('invBody').innerHTML = (r.invites || []).map(i => `<tr>
    <td class="mono">${i.code}</td><td>${i.usedCount} / ${i.maxUses}</td><td>${i.rewardCera}</td><td>${i.note || '-'}</td>
    <td>${i.disabled ? '<span class="badge badge-err">禁用</span>' : '<span class="badge badge-ok">有效</span>'}</td>
    <td><button class="sm secondary" onclick="toggleInv('${i.code}',${!i.disabled})">${i.disabled ? '启用' : '禁用'}</button></td></tr>`).join('');
}
$('btnCreateInv').onclick = async () => {
  const r = await api('/api/admin/invites', {
    method: 'POST',
    body: JSON.stringify({
      customCode: $('invCustom').value.trim() || null,
      count: +$('invCount').value || 1,
      maxUses: +$('invMaxUses').value || 1,
      rewardCera: +$('invCera').value || 0,
      rewardItemId: 0, rewardItemQty: 0,
      note: $('invNote').value.trim()
    })
  });
  toast(r.ok ? `已生成 ${r.codes.length} 个邀请码` : '失败', !r.ok);
  $('invCustom').value = ''; loadInvites();
};
window.toggleInv = async (code, disabled) => {
  await api(`/api/admin/invites/${encodeURIComponent(code)}/toggle`, { method: 'POST', body: JSON.stringify({ disabled }) });
  loadInvites();
};

// =========================================================================
// 9. Abyss Ranking
// =========================================================================
async function loadAbyss(week) {
  const qs = week ? `?week=${encodeURIComponent(week)}` : '';
  const r = await api('/api/admin/abyss-ranking' + qs);
  if (!r.ok) return;
  $('abyssWeekSel').innerHTML = (r.weeks || []).map(w => `<option value="${w}" ${w === r.currentWeek ? 'selected' : ''}>${w}</option>`).join('');
  $('abyssBody').innerHTML = (r.rows || []).map(x => `<tr>
    <td>#${x.rank}</td><td>${x.characterName}</td><td class="mono">${x.account}</td>
    <td><strong>${x.epics}</strong></td><td>${x.ceraRewarded}</td><td>${x.lastItemName}</td></tr>`).join('') || '<tr><td colspan="6" style="color:var(--muted)">本周暂无史诗掉落统计</td></tr>';
}
$('abyssWeekSel').onchange = () => loadAbyss($('abyssWeekSel').value);
$('btnRefreshAbyss').onclick = () => loadAbyss($('abyssWeekSel').value);

// =========================================================================
// 10. Updates & Audit
// =========================================================================
async function loadUpdates() {
  const r = await api('/api/admin/updates');
  if (!r.ok) return;
  $('updBody').innerHTML = (r.manifest.files || []).map(f =>
    `<tr><td class="mono">${f.relativePath}</td><td>${fmtBytes(f.bytes)}</td><td class="mono" style="font-size:11px">${f.sha256}</td></tr>`
  ).join('') || '<tr><td colspan="3" style="color:var(--muted)">未配置补丁目录或目录下无文件</td></tr>';
}
$('btnRefreshUpd').onclick = async () => {
  const r = await api('/api/admin/updates/refresh', { method: 'POST' });
  toast(r.ok ? `已刷新更新清单（共 ${r.manifest.files.length} 个文件）` : '失败', !r.ok);
  loadUpdates();
};
async function loadAudit() {
  const r = await api('/api/admin/audit?limit=150');
  if (!r.ok) return;
  $('auditBody').innerHTML = (r.rows || []).map(a => `<tr>
    <td>${fmtTime(a.utc)}</td><td>${a.operator}</td><td class="mono">${a.action}</td><td>${a.target}</td>
    <td>${a.ok ? '<span class="badge badge-ok">OK</span>' : '<span class="badge badge-err">ERR</span>'}</td>
    <td style="max-width:300px;overflow:hidden;text-overflow:ellipsis">${a.detail}</td></tr>`).join('');
}

// Init
(async () => {
  try {
    const me = await api('/api/admin/me');
    if (me.ok) showApp(me.username); else showLogin();
  } catch { showLogin(); }
})();
