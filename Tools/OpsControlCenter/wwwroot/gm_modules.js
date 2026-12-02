// DNF95 GM v51 — 完整业务模块集：离线托管 / 背包仓库抽屉 / 邮件管理 / 活动排期 / 副本核查 / CDK与口令码 / GM操作记录

// =========================================================================
// 角色背包与仓库实时管理抽屉（直连 DfoServer inventory / edit / delete / clear / sort / unequip）
// =========================================================================
window.openInventoryDrawer = async function (account, charName, charId, gm) {
  gm.openDrawer(`背包与仓库 · ${charName}`, `${account} / 角色 #${charId || '?'}`, `<div class="card-hint">正在读取角色背包与仓库快照…</div>`);
  const res = await gm.api(`/api/admin/gm/characters/${encodeURIComponent(account)}/${encodeURIComponent(charName)}/inventory`);
  const body = document.getElementById('drawerBody');
  if (!res || !res.ok) {
    body.innerHTML = `<div class="warn-banner">读取背包失败：${gm.esc(res?.error || '服务端未运行或角色不存在')}</div>`;
    return;
  }

  // Normalize DfoServer inventory response into flat item list with container info
  const raw = res.data || res;
  const containers = [];
  const pushItems = (listId, label, arr) => {
    if (!Array.isArray(arr)) return;
    containers.push({ listId, label, items: arr });
  };
  if (Array.isArray(raw.containers)) {
    raw.containers.forEach(c => pushItems(c.container ?? c.list ?? c.id ?? 0, c.name || `容器 #${c.container ?? c.id}`, c.items || []));
  } else if (Array.isArray(raw.items)) {
    const grouped = new Map();
    raw.items.forEach(it => {
      const lid = it.list ?? it.container ?? 0;
      if (!grouped.has(lid)) grouped.set(lid, []);
      grouped.get(lid).push(it);
    });
    const NAMES = { 0: '装备栏', 1: '消耗品', 2: '材料', 3: '副职业', 4: '任务', 5: '装扮', 6: '宠物', 7: '穿戴中', 12: '角色仓库', 38: '账号金库', 46: '护石/符文' };
    for (const [lid, arr] of grouped.entries()) pushItems(lid, NAMES[lid] || `容器 #${lid}`, arr);
  } else {
    const MAP = [['equipment', 0, '装备栏'], ['equipped', 7, '穿戴中'], ['stackable', 1, '消耗品'], ['material', 2, '材料'], ['avatar', 5, '装扮'], ['creature', 6, '宠物'], ['cargo', 12, '仓库'], ['accountCargo', 38, '账号金库']];
    MAP.forEach(([k, lid, lbl]) => { if (Array.isArray(raw[k])) pushItems(lid, lbl, raw[k]); });
  }

  let activeList = containers[0]?.listId ?? 0;
  let filterQ = '';

  const renderInv = () => {
    const cur = containers.find(c => c.listId === activeList) || { listId: activeList, label: '空', items: [] };
    const rows = cur.items.filter(it => {
      if (!filterQ) return true;
      const id = String(it.itemId ?? it.id ?? '');
      const nm = String(it.name ?? '').toLowerCase();
      return id.includes(filterQ) || nm.includes(filterQ.toLowerCase());
    });
    body.innerHTML = `
      <div class="info-banner">删除物品与清空容器不可恢复；若角色正在游戏中，系统将按选项自动先强制小退再提交修改。</div>
      <div class="tab-strip">
        ${containers.length === 0 ? `<span class="card-hint">未解析到容器数据</span>` :
          containers.map(c => `<button class="tab-btn ${c.listId === activeList ? 'active' : ''}" data-inv-tab="${c.listId}">${gm.esc(c.label)} (${c.items.length})</button>`).join('')}
      </div>
      <div class="form-row" style="justify-content:space-between;margin-bottom:8px;">
        <input id="invFilter" type="text" placeholder="过滤物品名或 ID…" value="${gm.esc(filterQ)}" style="max-width:210px;" />
        <div class="form-row">
          <button class="btn btn-xs" id="btnInvSort">整理当前容器</button>
          <button class="btn btn-xs btn-danger" id="btnInvClear">清空当前容器</button>
          <button class="btn btn-xs" id="btnInvReload">刷新快照</button>
        </div>
      </div>
      <div class="table-wrap" style="max-height:calc(100vh - 280px);">
        <table>
          <thead><tr><th>槽位</th><th>物品</th><th>数量</th><th>强/锻</th><th style="width:120px;">操作</th></tr></thead>
          <tbody>
            ${rows.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:20px;">该容器暂无物品</td></tr>` :
              rows.map((it, idx) => {
                const iid = it.itemId ?? it.id ?? 0;
                const slot = it.slot ?? idx;
                const uid = it.uid ?? it.itemUid ?? 0;
                const cnt = it.count ?? it.quantity ?? 1;
                const up = it.upgrade ?? 0;
                const ref = it.refine ?? 0;
                return `
                  <tr>
                    <td class="mono">${slot}</td>
                    <td>
                      <div class="form-row" style="flex-wrap:nowrap;">
                        <img class="item-icon" src="/api/admin/catalog/icon/${iid}" onerror="this.style.visibility='hidden'" />
                        <div style="min-width:0;">
                          <div style="font-weight:500;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:170px;">${gm.esc(it.name || '物品 #' + iid)}</div>
                          <div class="item-id">#${iid} · UID ${uid}</div>
                        </div>
                      </div>
                    </td>
                    <td class="mono">${cnt}</td>
                    <td class="mono">+${up} / 锻${ref}</td>
                    <td>
                      ${uid > 0 ? `
                        <button class="btn btn-xs" data-ie-edit="${cur.listId}:${slot}:${uid}:${iid}:${cnt}:${up}:${ref}">改属性</button>
                        ${cur.listId === 7 ? `<button class="btn btn-xs" data-ie-unequip="${slot}:${iid}:${uid}">卸下</button>` : `<button class="btn btn-xs btn-danger" data-ie-del="${cur.listId}:${slot}:${uid}">删</button>`}
                      ` : '<span class="card-hint">只读</span>'}
                    </td>
                  </tr>
                `;
              }).join('')}
          </tbody>
        </table>
      </div>
    `;
    body.querySelectorAll('[data-inv-tab]').forEach(b => { b.onclick = () => { activeList = Number(b.dataset.invTab); renderInv(); }; });
    document.getElementById('invFilter').oninput = e => { filterQ = e.target.value; renderInv(); };
    document.getElementById('btnInvReload').onclick = () => window.openInventoryDrawer(account, charName, charId, gm);
    document.getElementById('btnInvSort').onclick = async () => {
      const r = await gm.api('/api/admin/gm/items/sort', { method: 'POST', body: JSON.stringify({ account, name: charName, characterId: charId || 0, container: activeList, returnFirst: true, confirm: true }) });
      gm.toast(r?.ok ? '容器已整理' : (r?.error || '整理失败'), !!r?.ok);
      if (r?.ok) window.openInventoryDrawer(account, charName, charId, gm);
    };
    document.getElementById('btnInvClear').onclick = async () => {
      if (!confirm(`危险操作：确认清空【${charName}】的「${cur.label}」全部物品？`)) return;
      const r = await gm.api('/api/admin/gm/items/clear', { method: 'POST', body: JSON.stringify({ account, name: charName, container: activeList, returnFirst: true, confirm: true }) });
      gm.toast(r?.ok ? '已清空容器' : (r?.error || '清空失败'), !!r?.ok);
      if (r?.ok) window.openInventoryDrawer(account, charName, charId, gm);
    };
    body.querySelectorAll('[data-ie-del]').forEach(b => {
      b.onclick = async () => {
        if (!confirm(`确认永久删除物品 ${b.dataset.ieDel}？`)) return;
        const r = await gm.api('/api/admin/gm/items/delete', { method: 'POST', body: JSON.stringify({ account, name: charName, refs: [b.dataset.ieDel], returnFirst: true, confirm: true }) });
        gm.toast(r?.ok ? '已删除物品' : (r?.error || '删除失败'), !!r?.ok);
        if (r?.ok) window.openInventoryDrawer(account, charName, charId, gm);
      };
    });
    body.querySelectorAll('[data-ie-unequip]').forEach(b => {
      b.onclick = async () => {
        const [slot, iid, uid] = b.dataset.ieUnequip.split(':');
        const r = await gm.api('/api/admin/gm/items/unequip', { method: 'POST', body: JSON.stringify({ account, name: charName, characterId: charId || 0, slot: Number(slot), itemId: Number(iid), uidText: uid, returnFirst: true, confirm: true }) });
        gm.toast(r?.ok ? '已卸下到背包' : (r?.error || '卸下失败'), !!r?.ok);
        if (r?.ok) window.openInventoryDrawer(account, charName, charId, gm);
      };
    });
    body.querySelectorAll('[data-ie-edit]').forEach(b => {
      b.onclick = () => {
        const [list, slot, uid, iid, cnt, up, ref] = b.dataset.ieEdit.split(':').map(Number);
        gm.openModal(`修改物品属性 · #${iid}`, `
          <div class="grid-2">
            <div class="field"><label class="field-label">数量 (1–99999)</label><input id="edCnt" type="number" min="1" max="99999" value="${cnt}" /></div>
            <div class="field"><label class="field-label">强化等级 (0–31)</label><input id="edUp" type="number" min="0" max="31" value="${up}" /></div>
            <div class="field"><label class="field-label">锻造等级 (0–8)</label><input id="edRef" type="number" min="0" max="99" value="${ref}" /></div>
            <div class="field"><label class="field-label">增幅（如 amp:3:100，留空不改）</label><input id="edAmp" type="text" placeholder="amp:3:100" /></div>
          </div>
          <label class="form-row"><input type="checkbox" id="edClearPer" /> 清除物品到期期限（改为永久）</label>
        `, async () => {
          const amp = document.getElementById('edAmp').value.trim();
          const payload = {
            account, name: charName, list, slot, uid,
            count: Number(document.getElementById('edCnt').value) || cnt,
            upgrade: Number(document.getElementById('edUp').value) || 0,
            refine: Number(document.getElementById('edRef').value) || 0,
            amp: amp || null,
            clearPeriod: document.getElementById('edClearPer').checked ? true : null,
            returnFirst: true, confirm: true
          };
          const r = await gm.api('/api/admin/gm/items/edit', { method: 'POST', body: JSON.stringify(payload) });
          gm.toast(r?.ok ? '物品属性已更新' : (r?.error || '修改失败'), !!r?.ok);
          if (r?.ok) { gm.closeModal(); window.openInventoryDrawer(account, charName, charId, gm); }
        }, '确认修改');
      };
    });
  };
  renderInv();
};

// =========================================================================
// 模块 1B：玩家离线托管（完整面板 + 域持久化 + 插件扩展点）
// =========================================================================
window.renderHostingTab = async function (container, gm) {
  const envRes = await gm.api('/api/admin/gm-ext/domains/hosting');
  const env = envRes?.ok ? envRes : { revision: 1, content: {} };
  const c = {
    enabled: false, privateStoreEnabled: false, disjointStoreEnabled: false,
    maxPlayers: 100, maxMinutes: 480, allPublicAreas: true,
    allowedAreas: [], activeSessions: [], ...(env.content || {})
  };
  const subTab = gm.state.hostingTab || 'sessions';
  const sessions = c.activeSessions || [];

  container.innerHTML = `
    <div class="info-banner">
      <strong>玩家离线托管</strong> <span class="badge badge-hook">已持久化·待服务端托管插件接入</span><br/>
      支持配置公共城镇站街、离线摆摊与离线分解机开关、人数与时长上限（0–1440 分钟）及允许区域白名单；副本/团本/赛丽亚房间/公会基地自动排除。
    </div>
    <div class="tab-strip">
      <button class="tab-btn ${subTab === 'sessions' ? 'active' : ''}" data-htab="sessions">当前托管 (${sessions.length})</button>
      <button class="tab-btn ${subTab === 'settings' ? 'active' : ''}" data-htab="settings">托管设置</button>
    </div>
    <div id="hostBody"></div>
  `;
  container.querySelectorAll('[data-htab]').forEach(b => { b.onclick = () => { gm.state.hostingTab = b.dataset.htab; window.renderHostingTab(container, gm); }; });
  const hBody = document.getElementById('hostBody');

  if (subTab === 'sessions') {
    hBody.innerHTML = `
      <div class="card">
        <div class="card-head">
          <div class="card-title">当前在线托管角色 <span class="card-hint">服务端已保存：站街 ${c.enabled ? '开启' : '关闭'} · 摆摊 ${c.privateStoreEnabled ? '开启' : '关闭'} · 分解机 ${c.disjointStoreEnabled ? '开启' : '关闭'}</span></div>
          <button class="btn btn-sm" id="btnRefHost">刷新状态</button>
        </div>
        <div class="table-wrap" style="max-height:360px;">
          <table>
            <thead><tr><th>角色名</th><th>账号</th><th>托管类型</th><th>频道 / 城镇</th><th>开始时间</th><th>剩余时长</th><th>操作</th></tr></thead>
            <tbody>
              ${sessions.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:26px;">当前没有进行中的离线托管角色</td></tr>` :
                sessions.map((s, i) => `
                  <tr>
                    <td><strong>${gm.esc(s.characterName)}</strong></td>
                    <td class="mono">${gm.esc(s.account)}</td>
                    <td><span class="badge badge-accent">${gm.esc(s.type || '离线站街')}</span></td>
                    <td>${gm.esc(s.area || '公共城镇')}</td>
                    <td class="mono">${gm.fmtTime(s.startedAt)}</td>
                    <td class="mono">${s.remaining || '不限'}</td>
                    <td><button class="btn btn-xs btn-danger" data-end-host="${i}">强制结束</button></td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnRefHost').onclick = () => window.renderHostingTab(container, gm);
    hBody.querySelectorAll('[data-end-host]').forEach(b => {
      b.onclick = async () => {
        sessions.splice(Number(b.dataset.endHost), 1);
        c.activeSessions = sessions;
        await gm.api('/api/admin/gm-ext/domains/hosting', { method: 'POST', body: JSON.stringify({ expectedRevision: env.revision, content: c }) });
        gm.toast('已结束所选托管', true);
        window.renderHostingTab(container, gm);
      };
    });
    return;
  }

  // 托管设置
  const areas = (c.allowedAreas || []).map(x => ({ ...x }));
  const renderHostCfg = () => {
    hBody.innerHTML = `
      <div class="card">
        <div class="card-head"><div class="card-title">玩家离线托管配置</div><span class="card-hint mono">rev ${env.revision}</span></div>
        <div class="toggle-row"><div><div class="t-title">启用离线站街总开关</div><div class="t-desc">关闭后立刻终止现有托管，玩家退出游戏不再自动挂机。</div></div><label class="switch"><input type="checkbox" id="hEn" ${c.enabled ? 'checked' : ''} /><span class="slider"></span></label></div>
        <div class="toggle-row"><div><div class="t-title">允许离线摆摊</div><div class="t-desc">摆好摊后直接退出游戏自动接管，主人重登先结清交易再收摊。</div></div><label class="switch"><input type="checkbox" id="hStore" ${c.privateStoreEnabled ? 'checked' : ''} /><span class="slider"></span></label></div>
        <div class="toggle-row"><div><div class="t-title">允许离线分解机</div><div class="t-desc">有耐久的分解机支持离线托管，耐久耗尽自动结束。</div></div><label class="switch"><input type="checkbox" id="hDisj" ${c.disjointStoreEnabled ? 'checked' : ''} /><span class="slider"></span></label></div>
        <div class="grid-2" style="margin-top:12px;">
          <div class="field"><label class="field-label">全服最大托管人数</label><input id="hMaxP" type="number" min="1" max="2000" value="${c.maxPlayers ?? 100}" /></div>
          <div class="field"><label class="field-label">单次最长托管时长（0–1440 分钟，0=不限）</label><input id="hMaxM" type="number" min="0" max="1440" value="${c.maxMinutes ?? 480}" /></div>
        </div>
        <div class="toggle-row"><div><div class="t-title">一键允许所有公共城镇区域</div><div class="t-desc">取消勾选后，仅放行下方列表中的指定频道与城镇地图。</div></div><label class="switch"><input type="checkbox" id="hAllArea" ${c.allPublicAreas ? 'checked' : ''} /><span class="slider"></span></label></div>
        <div id="hostAreaBox" class="${c.allPublicAreas ? 'hidden' : ''}" style="margin-top:10px;">
          <div class="card-head">
            <div class="card-title">允许托管的频道与城镇白名单 (${areas.length})</div>
            <button class="btn btn-xs" id="btnAddHostArea">+ 加入允许区域</button>
          </div>
          <div class="table-wrap" style="max-height:170px;">
            <table>
              <thead><tr><th>频道</th><th>城镇</th><th>地图范围</th><th style="width:70px;">操作</th></tr></thead>
              <tbody>
                ${areas.length === 0 ? `<tr><td colspan="4" style="text-align:center;color:var(--text-3);padding:14px;">未选择任何区域（表示不开放任何地点）</td></tr>` :
                  areas.map((a, i) => `<tr><td class="mono">${gm.esc(a.channelName || '#' + a.channelId)}</td><td>${gm.esc(a.townName)}</td><td>${gm.esc(a.mapName)}</td><td><button class="btn btn-xs btn-danger" data-rm-ha="${i}">移除</button></td></tr>`).join('')}
              </tbody>
            </table>
          </div>
        </div>
        <div class="form-row" style="justify-content:flex-end;margin-top:14px;">
          <button class="btn btn-primary" id="btnSaveHost">保存托管配置</button>
        </div>
      </div>
    `;
    document.getElementById('hAllArea').onchange = e => { c.allPublicAreas = e.target.checked; renderHostCfg(); };
    hBody.querySelectorAll('[data-rm-ha]').forEach(b => { b.onclick = () => { areas.splice(Number(b.dataset.rmHa), 1); renderHostCfg(); }; });
    const addBtn = document.getElementById('btnAddHostArea');
    if (addBtn) addBtn.onclick = () => {
      gm.openModal('加入允许托管区域', `
        <div class="field"><label class="field-label">频道名称 / 编号</label><input id="haCh" type="text" value="普通频道 12" /></div>
        <div class="field"><label class="field-label">公共城镇名称</label><input id="haTown" type="text" value="黑市 / 哈林" /></div>
        <div class="field"><label class="field-label">地图范围</label><input id="haMap" type="text" value="该城镇全部公共地图" /></div>
      `, () => {
        areas.push({ channelId: 12, channelName: document.getElementById('haCh').value.trim(), townName: document.getElementById('haTown').value.trim(), mapName: document.getElementById('haMap').value.trim() });
        gm.closeModal();
        renderHostCfg();
      }, '加入');
    };
    document.getElementById('btnSaveHost').onclick = async () => {
      const mins = Number(document.getElementById('hMaxM').value);
      if (isNaN(mins) || mins < 0 || mins > 1440) return gm.toast('托管时长须为 0–1440 分钟', false);
      const next = {
        ...c,
        enabled: document.getElementById('hEn').checked,
        privateStoreEnabled: document.getElementById('hStore').checked,
        disjointStoreEnabled: document.getElementById('hDisj').checked,
        maxPlayers: Math.max(1, Number(document.getElementById('hMaxP').value) || 100),
        maxMinutes: mins,
        allPublicAreas: document.getElementById('hAllArea').checked,
        allowedAreas: areas
      };
      const r = await gm.api('/api/admin/gm-ext/domains/hosting', { method: 'POST', body: JSON.stringify({ expectedRevision: env.revision, content: next }) });
      if (r?.ok) { gm.toast('离线托管配置已保存', true); window.renderHostingTab(container, gm); }
      else gm.toast(r?.error || '保存失败', false);
    };
  };
  renderHostCfg();
};

// =========================================================================
// 模块 2：邮件管理（全服实时邮箱检索与清理 + GM 发件历史 + 邮件模板库）
// =========================================================================
window.renderMailModule = async function (box, gm) {
  const tab = gm.state.mailTab || 'mailbox';
  box.innerHTML = `
    <div class="page-head">
      <div>
        <h2>邮件管理</h2>
        <div class="page-sub">实时检索全服角色游戏邮箱（支持按时间/状态/物品过滤、单删批删、代领与清空未领取），并管理发件历史与模板。</div>
      </div>
      <div class="page-actions">
        <button class="btn btn-sm btn-danger" id="btnClearAllUnclaimed">清空全服未领取邮件</button>
        <button class="btn btn-sm btn-primary" id="btnGoMailSend">前往同屏发件</button>
      </div>
    </div>
    <div class="tab-strip">
      <button class="tab-btn ${tab === 'mailbox' ? 'active' : ''}" data-mtab="mailbox">全服实时邮箱</button>
      <button class="tab-btn ${tab === 'history' ? 'active' : ''}" data-mtab="history">GM 发件历史</button>
      <button class="tab-btn ${tab === 'templates' ? 'active' : ''}" data-mtab="templates">邮件模板库</button>
    </div>
    <div id="mailBody"></div>
  `;
  box.querySelectorAll('[data-mtab]').forEach(b => { b.onclick = () => { gm.state.mailTab = b.dataset.mtab; window.renderMailModule(box, gm); }; });
  document.getElementById('btnGoMailSend').onclick = () => { gm.state.page = 'accounts'; gm.state.acctSubTab = 'accounts'; gm.renderCurrentPage(); };
  document.getElementById('btnClearAllUnclaimed').onclick = () => {
    gm.openModal('删除全服未领取邮件（高危操作）', `
      <div class="danger-banner">将对全服所有角色邮箱执行未领取邮件强制删除，不受七天范围或筛选条件限制，附件与金币一并清除，不可恢复！</div>
      <div class="field"><label class="field-label">请输入精确确认口令：<code>清空未领邮件</code></label><input id="mClrPhrase" type="text" placeholder="清空未领邮件" /></div>
    `, async () => {
      const phrase = document.getElementById('mClrPhrase').value.trim();
      const r = await gm.api('/api/admin/gm-mailbox/clear-unclaimed', { method: 'POST', body: JSON.stringify({ confirmPhrase: phrase }) });
      gm.toast(r?.message || r?.error || '完成', !!r?.ok);
      if (r?.ok) { gm.closeModal(); window.renderMailModule(box, gm); }
    }, '确认清空全服');
  };

  const body = document.getElementById('mailBody');

  if (tab === 'mailbox') {
    const f = gm.state.mailboxFilter || { days: 7, account: '', character: '', q: '', mailId: '', itemId: '', claimed: 'all' };
    gm.state.mailboxFilter = f;
    const qs = new URLSearchParams({
      days: String(f.days), account: f.account, character: f.character, q: f.q,
      mailId: f.mailId, itemId: f.itemId, claimed: f.claimed, limit: '200'
    });
    const res = await gm.api('/api/admin/gm-mailbox/query?' + qs.toString());
    const items = res?.items || [];
    const st = res?.stats || { total: 0, unclaimed: 0, claimed: 0, scannedCharacters: 0 };
    const checkedKeys = new Set();

    body.innerHTML = `
      <div class="kpi-strip">
        <div class="kpi-card"><div class="kpi-label">筛选命中邮件</div><div class="kpi-val accent">${st.total}</div></div>
        <div class="kpi-card"><div class="kpi-label">未领取邮件</div><div class="kpi-val amber">${st.unclaimed}</div></div>
        <div class="kpi-card"><div class="kpi-label">已领取 / 纯文本</div><div class="kpi-val emerald">${st.claimed}</div></div>
        <div class="kpi-card"><div class="kpi-label">扫描角色数</div><div class="kpi-val">${st.scannedCharacters}</div></div>
      </div>
      <div class="card compact">
        <div class="form-row" style="margin-bottom:8px;">
          ${[[1,'今天'],[3,'近三天'],[7,'近七天'],[0,'全部时间']].map(([d, l]) => `<button class="btn btn-xs ${f.days === d ? 'btn-active' : ''}" data-mdays="${d}">${l}</button>`).join('')}
          <input id="mfAcct" type="text" placeholder="账号" value="${gm.esc(f.account)}" style="width:120px;" />
          <input id="mfChar" type="text" placeholder="角色名/ID" value="${gm.esc(f.character)}" style="width:120px;" />
          <input id="mfQ" type="text" placeholder="标题/关键词/发件人" value="${gm.esc(f.q)}" style="width:165px;" />
          <input id="mfItem" type="number" placeholder="附件物品ID" value="${gm.esc(f.itemId)}" style="width:110px;" />
          <select id="mfClaimed" style="width:105px;">
            <option value="all" ${f.claimed === 'all' ? 'selected' : ''}>全部状态</option>
            <option value="unclaimed" ${f.claimed === 'unclaimed' ? 'selected' : ''}>仅未领取</option>
            <option value="claimed" ${f.claimed === 'claimed' ? 'selected' : ''}>仅已领取</option>
          </select>
          <button class="btn btn-sm btn-primary" id="btnQueryMailbox">查询</button>
          <button class="btn btn-sm" id="btnResetMailbox">重置</button>
        </div>
        <div class="card-head" style="margin-bottom:6px;">
          <div class="card-title">邮件列表 <span class="card-hint">点击行查看详情 · 勾选可批量删除</span></div>
          <button class="btn btn-xs btn-danger" id="btnDelSelectedMails">删除选中邮件</button>
        </div>
        <div class="table-wrap" style="max-height:380px;">
          <table>
            <thead><tr><th style="width:28px;"><input type="checkbox" id="chkAllMails" /></th><th>邮件ID</th><th>收件人（账号/角色）</th><th>标题</th><th>金币 / 附件</th><th>状态</th><th style="width:110px;">操作</th></tr></thead>
            <tbody>
              ${items.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:24px;">当前筛选条件下暂无游戏邮箱记录</td></tr>` :
                items.map((m, idx) => `
                  <tr data-mail-row="${idx}" style="cursor:pointer;">
                    <td onclick="event.stopPropagation()"><input type="checkbox" class="mchk" data-midx="${idx}" /></td>
                    <td class="mono">#${m.mailId}</td>
                    <td><strong>${gm.esc(m.characterName)}</strong> <span class="item-id">${gm.esc(m.account)}</span></td>
                    <td>${gm.esc(m.title)}</td>
                    <td class="mono">${m.gold > 0 ? `${Number(m.gold).toLocaleString()} 金币 ` : ''}${m.itemId > 0 ? `<span class="badge badge-accent">${gm.esc(m.itemName)} ×${m.itemCount}${m.upgrade > 0 ? ' +' + m.upgrade : ''}</span>` : (m.gold === 0 ? '—' : '')}</td>
                    <td><span class="badge ${m.isClaimed ? 'badge-muted' : 'badge-hook'}">${m.isClaimed ? '已领取' : '未领取'}</span></td>
                    <td onclick="event.stopPropagation()">
                      ${!m.isClaimed ? `<button class="btn btn-xs" data-m-claim="${idx}">代领</button>` : ''}
                      <button class="btn btn-xs btn-danger" data-m-del="${idx}">删除</button>
                    </td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    const applyFilter = () => {
      f.account = document.getElementById('mfAcct').value.trim();
      f.character = document.getElementById('mfChar').value.trim();
      f.q = document.getElementById('mfQ').value.trim();
      f.itemId = document.getElementById('mfItem').value.trim();
      f.claimed = document.getElementById('mfClaimed').value;
      window.renderMailModule(box, gm);
    };
    body.querySelectorAll('[data-mdays]').forEach(b => { b.onclick = () => { f.days = Number(b.dataset.mdays); applyFilter(); }; });
    document.getElementById('btnQueryMailbox').onclick = applyFilter;
    document.getElementById('btnResetMailbox').onclick = () => { gm.state.mailboxFilter = { days: 7, account: '', character: '', q: '', mailId: '', itemId: '', claimed: 'all' }; window.renderMailModule(box, gm); };
    document.getElementById('chkAllMails').onchange = e => {
      body.querySelectorAll('.mchk').forEach(c => { c.checked = e.target.checked; if (e.target.checked) checkedKeys.add(Number(c.dataset.midx)); else checkedKeys.delete(Number(c.dataset.midx)); });
    };
    body.querySelectorAll('.mchk').forEach(c => { c.onchange = () => { if (c.checked) checkedKeys.add(Number(c.dataset.midx)); else checkedKeys.delete(Number(c.dataset.midx)); }; });
    body.querySelectorAll('[data-mail-row]').forEach(tr => {
      tr.onclick = () => {
        const m = items[Number(tr.dataset.mailRow)];
        gm.openDrawer(`邮件详情 #${m.mailId}`, `${m.account} / ${m.characterName}`, `
          <div class="card card-alt">
            <div class="field"><label class="field-label">标题</label><div><strong>${gm.esc(m.title)}</strong></div></div>
            <div class="grid-2">
              <div class="field"><label class="field-label">发件人</label><div>${gm.esc(m.sender)}</div></div>
              <div class="field"><label class="field-label">状态</label><div><span class="badge ${m.isClaimed ? 'badge-muted' : 'badge-hook'}">${m.isClaimed ? '已领取' : '未领取'}</span> ${m.isRead ? '已读' : '未读'}</div></div>
              <div class="field"><label class="field-label">随附金币</label><div class="mono">${Number(m.gold).toLocaleString()}</div></div>
              <div class="field"><label class="field-label">发送时间</label><div class="mono">${gm.fmtTime(m.sendTime)}</div></div>
            </div>
            <div class="field"><label class="field-label">附带物品</label>
              <div>${m.itemId > 0 ? `<div class="form-row"><img class="item-icon" src="/api/admin/catalog/icon/${m.itemId}" onerror="this.style.visibility='hidden'" /><span><strong>${gm.esc(m.itemName)}</strong> (#${m.itemId}) × ${m.itemCount} · 强化 +${m.upgrade} / 锻造 +${m.refine}</span></div>` : '无物品附件'}</div>
            </div>
          </div>
          <div class="form-row" style="justify-content:flex-end;">
            ${!m.isClaimed ? `<button class="btn btn-sm" id="drClaimMail">GM 代领入包</button>` : ''}
            <button class="btn btn-sm btn-danger" id="drDelMail">强制删除此邮件</button>
          </div>
        `);
        if (document.getElementById('drClaimMail')) {
          document.getElementById('drClaimMail').onclick = async () => {
            const r = await gm.api('/api/admin/gm-mailbox/claim', { method: 'POST', body: JSON.stringify({ account: m.account, characterName: m.characterName, characterId: m.characterId, mailIds: [m.mailId], all: false }) });
            gm.toast(r?.message || '完成', !!r?.ok);
            if (r?.ok) { gm.closeDrawer(); window.renderMailModule(box, gm); }
          };
        }
        document.getElementById('drDelMail').onclick = async () => {
          if (!confirm(`确认强制删除 #${m.mailId}？`)) return;
          const r = await gm.api('/api/admin/gm-mailbox/delete', { method: 'POST', body: JSON.stringify({ entries: [{ account: m.account, characterName: m.characterName, mailId: m.mailId }] }) });
          gm.toast(r?.message || '完成', !!r?.ok);
          if (r?.ok) { gm.closeDrawer(); window.renderMailModule(box, gm); }
        };
      };
    });
    body.querySelectorAll('[data-m-del]').forEach(b => {
      b.onclick = async () => {
        const m = items[Number(b.dataset.mDel)];
        if (!confirm(`确认删除 ${m.characterName} 的邮件 #${m.mailId}？`)) return;
        const r = await gm.api('/api/admin/gm-mailbox/delete', { method: 'POST', body: JSON.stringify({ entries: [{ account: m.account, characterName: m.characterName, mailId: m.mailId }] }) });
        gm.toast(r?.message || '完成', !!r?.ok);
        if (r?.ok) window.renderMailModule(box, gm);
      };
    });
    body.querySelectorAll('[data-m-claim]').forEach(b => {
      b.onclick = async () => {
        const m = items[Number(b.dataset.mClaim)];
        const r = await gm.api('/api/admin/gm-mailbox/claim', { method: 'POST', body: JSON.stringify({ account: m.account, characterName: m.characterName, characterId: m.characterId, mailIds: [m.mailId], all: false }) });
        gm.toast(r?.message || '完成', !!r?.ok);
        if (r?.ok) window.renderMailModule(box, gm);
      };
    });
    document.getElementById('btnDelSelectedMails').onclick = async () => {
      const sel = Array.from(checkedKeys).map(i => items[i]).filter(Boolean);
      if (!sel.length) return gm.toast('请先勾选要删除的邮件', false);
      if (!confirm(`确认批量强制删除选中的 ${sel.length} 封邮件？`)) return;
      const r = await gm.api('/api/admin/gm-mailbox/delete', { method: 'POST', body: JSON.stringify({ entries: sel.map(m => ({ account: m.account, characterName: m.characterName, mailId: m.mailId })) }) });
      gm.toast(r?.message || '完成', !!r?.ok);
      if (r?.ok) window.renderMailModule(box, gm);
    };
    return;
  }

  if (tab === 'history') {
    const histRes = await gm.api('/api/admin/mail-history?limit=200');
    const hist = histRes?.rows || [];
    body.innerHTML = `
      <div class="card">
        <div class="card-head"><div class="card-title">GM 发件历史记录 (${hist.length})</div></div>
        <div class="table-wrap" style="max-height:460px;">
          <table>
            <thead><tr><th>发送时间</th><th>操作员</th><th>收件目标</th><th>标题</th><th>金币</th><th>附件数</th><th>结果</th></tr></thead>
            <tbody>
              ${hist.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:20px;">暂无发件记录</td></tr>` :
                hist.map(h => `
                  <tr>
                    <td class="mono" style="white-space:nowrap;">${gm.fmtTime(h.createdAt)}</td>
                    <td>${gm.esc(h.operator)}</td>
                    <td><strong>${gm.esc(h.targetDesc)}</strong></td>
                    <td>${gm.esc(h.title)}</td>
                    <td class="mono">${Number(h.gold).toLocaleString()}</td>
                    <td class="mono">${JSON.parse(h.itemsJson || '[]').length}</td>
                    <td><span class="badge ${h.status.startsWith('OK') ? 'badge-live' : 'badge-danger'}">${gm.esc(h.status)}</span></td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    return;
  }

  // templates
  const tplRes = await gm.api('/api/admin/mail-templates');
  const tpls = tplRes?.templates || [];
  body.innerHTML = `
    <div class="card">
      <div class="card-head"><div class="card-title">邮件模板库 (${tpls.length})</div></div>
      <div class="table-wrap" style="max-height:460px;">
        <table>
          <thead><tr><th>模板名称</th><th>邮件标题</th><th>金币</th><th>附件数</th><th style="width:145px;">操作</th></tr></thead>
          <tbody>
            ${tpls.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:20px;">暂无邮件模板（可在账号管理页编辑后点击保存）</td></tr>` :
              tpls.map((t, i) => `
                <tr>
                  <td><strong>${gm.esc(t.name)}</strong></td>
                  <td>${gm.esc(t.title)}</td>
                  <td class="mono">${Number(t.gold).toLocaleString()}</td>
                  <td class="mono">${JSON.parse(t.itemsJson || '[]').length} 项</td>
                  <td>
                    <button class="btn btn-xs btn-primary" data-use-tpl="${i}">载入发件</button>
                    <button class="btn btn-xs btn-danger" data-del-tpl="${t.id}">删除</button>
                  </td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    </div>
  `;
  body.querySelectorAll('[data-use-tpl]').forEach(b => {
    b.onclick = () => {
      const t = tpls[Number(b.dataset.useTpl)];
      gm.state.mailTitle = t.title; gm.state.mailBody = t.body; gm.state.mailGold = t.gold;
      try { gm.state.mailBasket = JSON.parse(t.itemsJson || '[]'); } catch { gm.state.mailBasket = []; }
      gm.state.page = 'accounts'; gm.state.acctSubTab = 'accounts';
      gm.renderCurrentPage();
      gm.toast(`已载入模板「${t.name}」`, true);
    };
  });
  body.querySelectorAll('[data-del-tpl]').forEach(b => {
    b.onclick = async () => { await gm.api('/api/admin/mail-templates/' + b.dataset.delTpl, { method: 'DELETE' }); window.renderMailModule(box, gm); };
  });
};

// =========================================================================
// 模块 3：活动排期（5 类活动排期 + 执行记录 + 当前活动与福利/赛马/副本开放时间）
// =========================================================================
window.renderActivitiesModule = async function (box, gm) {
  const res = await gm.api('/api/admin/activities');
  const schedules = res?.schedules || [];
  const runs = res?.runs || [];
  const tab = gm.state.actTab || 'schedules';

  box.innerHTML = `
    <div class="page-head">
      <div><h2>活动排期</h2><div class="page-sub">安排限时活动、每日在线邮件、泡点、经验/深渊倍率与服务器内置活动（北京时间 UTC+08:00）。</div></div>
    </div>
    <div class="tab-strip">
      <button class="tab-btn ${tab === 'schedules' ? 'active' : ''}" data-atab="schedules">活动排期 (${schedules.length})</button>
      <button class="tab-btn ${tab === 'runs' ? 'active' : ''}" data-atab="runs">执行记录 (${runs.length})</button>
      <button class="tab-btn ${tab === 'control' ? 'active' : ''}" data-atab="control">当前活动与福利</button>
    </div>
    <div id="actBody"></div>
  `;
  box.querySelectorAll('[data-atab]').forEach(b => { b.onclick = () => { gm.state.actTab = b.dataset.atab; window.renderActivitiesModule(box, gm); }; });
  const body = document.getElementById('actBody');

  if (tab === 'runs') {
    body.innerHTML = `
      <div class="card">
        <div class="card-head"><div class="card-title">活动执行记录（最近 200 批）</div></div>
        <div class="table-wrap" style="max-height:480px;">
          <table>
            <thead><tr><th>执行时间</th><th>活动名称</th><th>类型</th><th>执行结果与快照</th><th style="width:72px;">状态</th></tr></thead>
            <tbody>
              ${runs.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:24px;">暂无执行记录</td></tr>` :
                runs.map(r => `
                  <tr>
                    <td class="mono" style="white-space:nowrap;">${gm.fmtTime(r.createdAt)}</td>
                    <td><strong>${gm.esc(r.scheduleName)}</strong></td>
                    <td><span class="badge badge-muted">${gm.esc(r.activityType)}</span></td>
                    <td>${gm.esc(r.summary)}</td>
                    <td><span class="badge ${r.ok ? 'badge-live' : 'badge-danger'}">${r.ok ? '成功' : '失败'}</span></td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    return;
  }

  if (tab === 'control') {
    const envRes = await gm.api('/api/admin/gm-ext/domains/activity-control');
    const env = envRes?.ok ? envRes : { revision: 1, content: {} };
    const c = env.content || {};
    const acts = c.activities || [];
    const disabledSet = new Set(c.disabledIds || []);
    const dgnSch = c.dungeonSchedules || {};
    const joust = c.joustRules || [];
    const q = (gm.state.actCtrlSearch || '').trim().toLowerCase();
    const list = acts.filter(a => !q || (a.name || '').toLowerCase().includes(q) || (a.desc || '').toLowerCase().includes(q));

    const saveActCtrl = async (nextContent, msg) => {
      const r = await gm.api('/api/admin/gm-ext/domains/activity-control', {
        method: 'POST', body: JSON.stringify({ expectedRevision: env.revision, content: nextContent })
      });
      if (r?.ok) { gm.toast(msg, true); window.renderActivitiesModule(box, gm); }
      else gm.toast(r?.error || '保存失败', false);
    };

    const fmtDgnSch = s => {
      if (!s || s.mode === 'always') return '每天全天开放';
      const names = ['日','一','二','三','四','五','六'];
      return `周${(s.weekdays || []).map(d => names[d]).join('/')} ${s.from || '00:00'}–${s.until || '23:59'}`;
    };

    body.innerHTML = `
      <div class="card">
        <div class="card-head">
          <div class="card-title">服务器活动即时开关与专属配置 <span class="card-hint mono">rev ${env.revision}</span></div>
          <input id="inpActCtrlQ" type="text" placeholder="搜索活动名称 / 说明…" value="${gm.esc(gm.state.actCtrlSearch || '')}" style="width:220px;" />
        </div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>活动名称</th><th>说明</th><th style="width:90px;">类型</th><th style="width:155px;">开放时间 / 模式</th><th style="width:90px;">状态</th><th style="width:190px;">操作</th></tr></thead>
            <tbody>
              ${list.map(a => {
                const off = disabledSet.has(a.id);
                const isBuy = a.id === 'buycount_account_shared';
                return `
                  <tr>
                    <td><strong>${gm.esc(a.name)}</strong></td>
                    <td style="color:var(--text-2);">${gm.esc(a.desc)}</td>
                    <td><span class="badge badge-muted">${a.kind === 'dungeon' ? '副本活动' : (a.kind === 'joust' ? '赛马活动' : '即时开关')}</span></td>
                    <td class="mono" style="font-size:11.5px;">${isBuy ? (c.buycountAccountShared !== false ? '账号共享' : '角色独立') : (a.kind === 'dungeon' ? fmtDgnSch(dgnSch[a.id]) : '全天即时')}</td>
                    <td><span class="badge ${off ? 'badge-danger' : 'badge-live'}">${off ? '已停用' : '启用中'}</span></td>
                    <td>
                      ${isBuy
                        ? `<button class="btn btn-xs btn-primary" data-act-buy="1">切为${c.buycountAccountShared !== false ? '角色独立' : '账号共享'}</button>`
                        : `<button class="btn btn-xs ${off ? 'btn-success' : 'btn-danger'}" data-act-tog="${gm.esc(a.id)}">${off ? '启用' : '停用'}</button>`}
                      ${a.kind === 'dungeon' ? `<button class="btn btn-xs" data-act-dgn="${gm.esc(a.id)}" data-act-name="${gm.esc(a.name)}">开放时间</button>` : ''}
                      ${a.kind === 'joust' ? `<button class="btn btn-xs btn-primary" id="btnOpenJoust">赛马赔率配置</button>` : ''}
                    </td>
                  </tr>
                `;
              }).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('inpActCtrlQ').oninput = e => { gm.state.actCtrlSearch = e.target.value; window.renderActivitiesModule(box, gm); };
    body.querySelectorAll('[data-act-buy]').forEach(b => {
      b.onclick = () => {
        const nextShared = !(c.buycountAccountShared !== false);
        saveActCtrl({ ...c, buycountAccountShared: nextShared }, `多买多送已切换为「${nextShared ? '账号共享' : '角色独立'}」`);
      };
    });
    body.querySelectorAll('[data-act-tog]').forEach(b => {
      b.onclick = () => {
        const id = b.dataset.actTog;
        const next = new Set(disabledSet);
        if (next.has(id)) next.delete(id); else next.add(id);
        saveActCtrl({ ...c, disabledIds: Array.from(next) }, `活动已${next.has(id) ? '停用' : '启用'}`);
      };
    });
    body.querySelectorAll('[data-act-dgn]').forEach(b => {
      b.onclick = () => {
        const id = b.dataset.actDgn, nm = b.dataset.actName;
        const cur = dgnSch[id] || { mode: 'always', weekdays: [1,2,3,4,5,6,0], from: '00:00', until: '23:59' };
        const WD = [[1,'周一'],[2,'周二'],[3,'周三'],[4,'周四'],[5,'周五'],[6,'周六'],[0,'周日']];
        gm.openModal(`${nm} · 开放时间`, `
          <div class="field"><label class="field-label">开放方式</label>
            <select id="dsMode"><option value="always" ${cur.mode === 'always' ? 'selected' : ''}>每天全天开放</option><option value="weekly" ${cur.mode === 'weekly' ? 'selected' : ''}>每周指定星期与时段</option></select>
          </div>
          <div class="field"><label class="field-label">开放星期</label>
            <div class="form-row">${WD.map(([d, l]) => `<label class="form-row" style="gap:4px;"><input type="checkbox" class="dsWd" value="${d}" ${(cur.weekdays || []).includes(d) ? 'checked' : ''} />${l}</label>`).join('')}</div>
          </div>
          <div class="grid-2">
            <div class="field"><label class="field-label">开始时间</label><input id="dsFrom" type="time" value="${gm.esc(cur.from || '00:00')}" /></div>
            <div class="field"><label class="field-label">结束时间</label><input id="dsUntil" type="time" value="${gm.esc(cur.until || '23:59')}" /></div>
          </div>
        `, () => {
          const wds = Array.from(document.querySelectorAll('.dsWd:checked')).map(x => Number(x.value));
          const nextSch = { ...dgnSch, [id]: { mode: document.getElementById('dsMode').value, weekdays: wds, from: document.getElementById('dsFrom').value, until: document.getElementById('dsUntil').value } };
          gm.closeModal();
          saveActCtrl({ ...c, dungeonSchedules: nextSch }, `${nm} 开放时间已保存`);
        }, '保存开放时间');
      };
    });
    const jb = document.getElementById('btnOpenJoust');
    if (jb) jb.onclick = () => {
      gm.openModal('赛马活动配置（7 固定骑士 + 1 神秘骑士）', `
        <div class="info-banner">指定出场时的夺冠概率（0–100%），其余骑士平分剩余概率；固定赔率 1–1000 倍（含本金），留空沿用支持量自动计算。</div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>骑士</th><th>夺冠概率 (%)</th><th>固定赔率 (倍)</th></tr></thead>
            <tbody>
              ${joust.map((k, i) => `
                <tr>
                  <td><strong>${gm.esc(k.name)}</strong></td>
                  <td><input type="number" step="0.1" min="0" max="100" placeholder="自动平分" value="${k.winRate ?? ''}" data-jr-w="${i}" /></td>
                  <td><input type="number" step="0.1" min="1" max="1000" placeholder="按支持量" value="${k.fixedOdds ?? ''}" data-jr-o="${i}" /></td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
      `, () => {
        const nextJ = joust.map((k, i) => {
          const wv = document.querySelector(`[data-jr-w="${i}"]`).value.trim();
          const ov = document.querySelector(`[data-jr-o="${i}"]`).value.trim();
          return { ...k, winRate: wv === '' ? null : Number(wv), fixedOdds: ov === '' ? null : Number(ov) };
        });
        const sumW = nextJ.reduce((s, k) => s + (k.winRate || 0), 0);
        if (sumW > 100) return gm.toast(`指定夺冠概率之和 (${sumW}%) 不能超过 100%`, false);
        gm.closeModal();
        saveActCtrl({ ...c, joustRules: nextJ }, '赛马配置已保存，下一轮生效');
      }, '保存赛马配置', true);
    };
    return;
  }

  // schedules editor + right list (5 types: daily_online_mail, online_points, party_exp_rate, hell_rate_weekly, native_event)
  const ed = gm.state.editingActivity || {
    id: null, name: '每日在线邮件', activityType: 'daily_online_mail', mode: 'range',
    startAt: Math.floor(Date.now() / 1000), endAt: Math.floor(Date.now() / 1000) + 7 * 86400,
    weekdays: [1,2,3,4,5,6,0], dailyTime: '20:00', eligibility: 'per_char_daily_online',
    mailTitle: '每日在线奖励', mailBody: '感谢您的支持，祝您游戏愉快！',
    gold: 0, items: [], params: { hellEquipmentCountPercent: 200, partyMonsterExpPercent: 200, intervalMinutes: 30, cera: 100, tokenCera: 0, dailyLimit: 0 }, enabled: true
  };
  gm.state.editingActivity = ed;
  const toLocalDt = sec => {
    const d = new Date((sec || Math.floor(Date.now() / 1000)) * 1000);
    const p = n => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
  };

  body.innerHTML = `
    <div class="grid-2" style="grid-template-columns:1.35fr 0.85fr;">
      <div class="card">
        <div class="card-head">
          <div><div class="card-title">编辑活动排期</div><div class="card-hint">常驻服务按北京时间自动执行并在到期时恢复原倍率</div></div>
          <button class="btn btn-xs" id="btnActNew">+ 新建活动</button>
        </div>
        <div class="grid-2">
          <div class="field"><label class="field-label">活动类型</label>
            <select id="aType">
              <option value="daily_online_mail" ${ed.activityType === 'daily_online_mail' ? 'selected' : ''}>每日在线邮件</option>
              <option value="online_points" ${ed.activityType === 'online_points' ? 'selected' : ''}>在线泡点</option>
              <option value="party_exp_rate" ${ed.activityType === 'party_exp_rate' ? 'selected' : ''}>组队经验倍率</option>
              <option value="hell_rate_weekly" ${ed.activityType === 'hell_rate_weekly' ? 'selected' : ''}>深渊装备数量倍率</option>
              <option value="native_event" ${ed.activityType === 'native_event' ? 'selected' : ''}>原生活动排期</option>
            </select>
          </div>
          <div class="field"><label class="field-label">生效方式</label>
            <select id="aMode">
              <option value="range" ${ed.mode === 'range' ? 'selected' : ''}>指定起止时间</option>
              <option value="weekly" ${ed.mode === 'weekly' ? 'selected' : ''}>每周指定星期</option>
              <option value="permanent" ${ed.mode === 'permanent' ? 'selected' : ''}>长期生效</option>
            </select>
          </div>
          <div class="field"><label class="field-label">活动名称</label><input id="aName" type="text" value="${gm.esc(ed.name)}" /></div>
          <div class="field"><label class="field-label">每日发送时刻</label><input id="aTime" type="time" value="${gm.esc(ed.dailyTime || '20:00')}" /></div>
          <div class="field"><label class="field-label">开始时间</label><input id="aStart" type="datetime-local" value="${toLocalDt(ed.startAt)}" /></div>
          <div class="field"><label class="field-label">结束时间</label><input id="aEnd" type="datetime-local" value="${toLocalDt(ed.endAt)}" /></div>
        </div>
        <div class="field">
          <label class="field-label">生效星期</label>
          <div class="form-row" style="gap:10px;">
            ${[['1','周一'],['2','周二'],['3','周三'],['4','周四'],['5','周五'],['6','周六'],['0','周日']].map(([d, lbl]) => `
              <label class="form-row" style="gap:4px;"><input type="checkbox" class="aWd" value="${d}" ${(ed.weekdays || []).includes(Number(d)) ? 'checked' : ''} />${lbl}</label>
            `).join('')}
          </div>
        </div>
        ${ed.activityType === 'hell_rate_weekly' ? `<div class="field"><label class="field-label">活动期间深渊装备数量倍率 (%)（到期自动恢复原值）</label><input id="aHellPct" type="number" min="10" max="1000" value="${ed.params?.hellEquipmentCountPercent ?? 200}" /></div>` : ''}
        ${ed.activityType === 'party_exp_rate' ? `<div class="field"><label class="field-label">活动期间组队经验倍率 (%)（到期自动恢复原值）</label><input id="aPartyPct" type="number" min="10" max="1000" value="${ed.params?.partyMonsterExpPercent ?? 200}" /></div>` : ''}
        ${ed.activityType === 'online_points' ? `
          <div class="grid-4">
            <div class="field"><label class="field-label">发放间隔(分)</label><input id="aPtsInt" type="number" min="1" value="${ed.params?.intervalMinutes ?? 30}" /></div>
            <div class="field"><label class="field-label">每次点券</label><input id="aPtsCera" type="number" min="0" value="${ed.params?.cera ?? 100}" /></div>
            <div class="field"><label class="field-label">每次代币券</label><input id="aPtsTok" type="number" min="0" value="${ed.params?.tokenCera ?? 0}" /></div>
            <div class="field"><label class="field-label">单账号日上限(0不限)</label><input id="aPtsLim" type="number" min="0" value="${ed.params?.dailyLimit ?? 0}" /></div>
          </div>
        ` : ''}
        <div class="grid-2">
          <div class="field"><label class="field-label">邮件标题</label><input id="aMTitle" type="text" value="${gm.esc(ed.mailTitle)}" /></div>
          <div class="field"><label class="field-label">随附金币</label><input id="aGold" type="number" min="0" value="${ed.gold || 0}" /></div>
        </div>
        <div class="field"><label class="field-label">邮件正文</label><textarea id="aMBody" rows="2">${gm.esc(ed.mailBody)}</textarea></div>
        <div class="card card-alt compact">
          <div class="card-head" style="margin-bottom:5px;">
            <div class="card-title">奖励附件 (${(ed.items || []).length} / 20)</div>
            <button class="btn btn-xs" id="btnActAddItem">+ 从 PVF 添加附件</button>
          </div>
          <div class="form-row">
            ${(ed.items || []).length === 0 ? '<span class="card-hint">暂无物品附件</span>' :
              (ed.items || []).map((it, i) => `<span class="badge badge-accent">${gm.esc(it.name || '#' + it.itemId)} ×${it.count} <a href="#" data-act-rm="${i}" style="color:var(--rose);text-decoration:none;margin-left:3px;">✕</a></span>`).join('')}
          </div>
        </div>
        <div class="form-row" style="justify-content:space-between;">
          <label class="form-row"><input type="checkbox" id="aEnabled" ${ed.enabled ? 'checked' : ''} /> 保存后启用</label>
          <div class="form-row">
            ${ed.id ? `<button class="btn btn-danger btn-sm" id="btnActDel">删除</button>` : ''}
            <button class="btn btn-primary" id="btnActSave">保存活动排期</button>
          </div>
        </div>
      </div>

      <div class="card">
        <div class="card-head"><div class="card-title">服务端已保存排期 (${schedules.length})</div></div>
        ${schedules.length === 0 ? `<div style="color:var(--text-3);padding:20px;text-align:center;">暂无已保存活动</div>` :
          schedules.map((s, i) => `
            <div class="activity-card ${ed.id === s.id ? 'active' : ''}" data-sel-act="${i}">
              <div style="display:flex;justify-content:space-between;align-items:center;">
                <strong>${gm.esc(s.name)}</strong>
                <span class="badge ${s.state === 'active' ? 'badge-live' : (s.enabled ? 'badge-sched' : 'badge-muted')}">${s.state === 'active' ? '进行中' : (s.enabled ? '待生效' : '已停用')}</span>
              </div>
              <div class="card-hint" style="margin-top:4px;">${gm.esc(s.activityType)} · 每日 ${gm.esc(s.dailyTime)}</div>
              <div class="card-hint mono" style="margin-top:2px;">上次执行: ${s.lastRunAt ? gm.fmtTime(s.lastRunAt) : '—'}</div>
            </div>
          `).join('')}
      </div>
    </div>
  `;
  document.getElementById('aType').onchange = e => { ed.activityType = e.target.value; window.renderActivitiesModule(box, gm); };
  document.getElementById('btnActNew').onclick = () => { gm.state.editingActivity = null; window.renderActivitiesModule(box, gm); };
  document.getElementById('btnActAddItem').onclick = () => {
    gm.openItemPickerModal(item => {
      const cnt = Number(prompt(`输入【${item.name}】数量：`, '1')) || 1;
      ed.items = ed.items || [];
      ed.items.push({ itemId: item.id, count: cnt, name: item.name });
      window.renderActivitiesModule(box, gm);
    });
  };
  body.querySelectorAll('[data-act-rm]').forEach(a => { a.onclick = e => { e.preventDefault(); ed.items.splice(Number(a.dataset.actRm), 1); window.renderActivitiesModule(box, gm); }; });
  body.querySelectorAll('[data-sel-act]').forEach(c => {
    c.onclick = () => {
      const s = schedules[Number(c.dataset.selAct)];
      gm.state.editingActivity = {
        id: s.id, name: s.name, activityType: s.activityType, mode: s.mode,
        startAt: s.startAt, endAt: s.endAt, weekdays: JSON.parse(s.weekdaysJson || '[]'),
        dailyTime: s.dailyTime, eligibility: s.eligibility, mailTitle: s.mailTitle,
        mailBody: s.mailBody, gold: s.gold, items: JSON.parse(s.itemsJson || '[]'),
        params: JSON.parse(s.paramsJson || '{}'), enabled: s.enabled
      };
      window.renderActivitiesModule(box, gm);
    };
  });
  if (document.getElementById('btnActDel')) {
    document.getElementById('btnActDel').onclick = async () => {
      if (!confirm('确认删除该活动排期？执行历史仍将保留。')) return;
      await gm.api('/api/admin/activities/' + ed.id, { method: 'DELETE' });
      gm.state.editingActivity = null;
      window.renderActivitiesModule(box, gm);
    };
  }
  document.getElementById('btnActSave').onclick = async () => {
    const weekdays = Array.from(body.querySelectorAll('.aWd:checked')).map(x => Number(x.value));
    const params = { ...(ed.params || {}) };
    if (document.getElementById('aHellPct')) params.hellEquipmentCountPercent = Number(document.getElementById('aHellPct').value) || 200;
    if (document.getElementById('aPartyPct')) params.partyMonsterExpPercent = Number(document.getElementById('aPartyPct').value) || 200;
    if (document.getElementById('aPtsInt')) {
      params.intervalMinutes = Number(document.getElementById('aPtsInt').value) || 30;
      params.cera = Number(document.getElementById('aPtsCera').value) || 0;
      params.tokenCera = Number(document.getElementById('aPtsTok').value) || 0;
      params.dailyLimit = Number(document.getElementById('aPtsLim').value) || 0;
    }
    const r = await gm.api('/api/admin/activities', {
      method: 'POST',
      body: JSON.stringify({
        id: ed.id, name: document.getElementById('aName').value.trim() || '定时活动',
        activityType: document.getElementById('aType').value, mode: document.getElementById('aMode').value,
        startAt: Math.floor(new Date(document.getElementById('aStart').value).getTime() / 1000) || 0,
        endAt: Math.floor(new Date(document.getElementById('aEnd').value).getTime() / 1000) || 0,
        weekdays, dailyTime: document.getElementById('aTime').value || '20:00',
        eligibility: 'per_char_daily_online',
        mailTitle: document.getElementById('aMTitle').value.trim(),
        mailBody: document.getElementById('aMBody').value.trim(),
        gold: Number(document.getElementById('aGold').value) || 0,
        items: ed.items || [], params, enabled: document.getElementById('aEnabled').checked
      })
    });
    if (r?.ok) { gm.toast('活动排期已保存', true); gm.state.editingActivity = null; window.renderActivitiesModule(box, gm); }
  };
};

// =========================================================================
// 模块 5：副本核查（逐局副本核查 + 异常检测规则 + 人工核查备注 + 全部原始记录）
// =========================================================================
window.renderDungeonAuditModule = async function (box, gm) {
  const tab = gm.state.auditTab || 'runs';
  const f = gm.state.auditFilter || { character: '', q: '', reviewStatus: 'all' };
  gm.state.auditFilter = f;

  const qs = new URLSearchParams({ character: f.character, q: f.q, reviewStatus: f.reviewStatus, limit: '200' });
  const r = await gm.api('/api/admin/dungeon-runs?' + qs.toString());
  const rules = r?.rules || { minClearMs: 3000, fastClearAction: 'Audit', freqWindowMinutes: 10, freqMaxRuns: 25 };
  const items = r?.items || [];

  box.innerHTML = `
    <div class="page-head">
      <div><h2>副本核查</h2><div class="page-sub">逐局查看副本过程与极速通关异常线索，配置检测规则并保存人工核查结论。</div></div>
      <div class="page-actions">
        <button class="btn btn-sm" id="btnAuditRules">异常检测规则</button>
        <button class="btn btn-sm" id="btnRefAudit">刷新记录</button>
      </div>
    </div>
    <div class="tab-strip">
      <button class="tab-btn ${tab === 'runs' ? 'active' : ''}" data-autab="runs">逐局副本核查 (${items.length})</button>
      <button class="tab-btn ${tab === 'raw' ? 'active' : ''}" data-autab="raw">全部原始记录</button>
    </div>
    <div id="auditBody"></div>
  `;
  box.querySelectorAll('[data-autab]').forEach(b => { b.onclick = () => { gm.state.auditTab = b.dataset.autab; window.renderDungeonAuditModule(box, gm); }; });
  document.getElementById('btnRefAudit').onclick = () => window.renderDungeonAuditModule(box, gm);
  document.getElementById('btnAuditRules').onclick = () => {
    gm.openModal('异常检测规则配置', `
      <div class="info-banner">0 表示关闭对应检测；规则提供核查线索或拦截结算（修改最小通关毫秒与拦截动作需重启 DfoServer 生效）。</div>
      <div class="grid-2">
        <div class="field"><label class="field-label">最低通关用时阈值 (毫秒，如 3000)</label><input id="arMinMs" type="number" min="0" max="600000" value="${rules.minClearMs}" /></div>
        <div class="field"><label class="field-label">极速通关动作</label>
          <select id="arAct"><option value="Audit" ${rules.fastClearAction !== 'Reject' ? 'selected' : ''}>仅记录线索 (Audit)</option><option value="Reject" ${rules.fastClearAction === 'Reject' ? 'selected' : ''}>拦截结算 (Reject)</option></select>
        </div>
        <div class="field"><label class="field-label">频率窗口 (分钟)</label><input id="arWin" type="number" min="0" max="1440" value="${rules.freqWindowMinutes}" /></div>
        <div class="field"><label class="field-label">窗口内最大局数</label><input id="arMax" type="number" min="0" max="10000" value="${rules.freqMaxRuns}" /></div>
      </div>
    `, async () => {
      const res = await gm.api('/api/admin/dungeon-runs/rules', {
        method: 'POST',
        body: JSON.stringify({
          minClearMs: Number(document.getElementById('arMinMs').value) || 0,
          fastClearAction: document.getElementById('arAct').value,
          freqWindowMinutes: Number(document.getElementById('arWin').value) || 0,
          freqMaxRuns: Number(document.getElementById('arMax').value) || 0
        })
      });
      gm.toast(res?.message || '已保存', !!res?.ok);
      if (res?.ok) { gm.closeModal(); window.renderDungeonAuditModule(box, gm); }
    }, '保存规则');
  };

  const body = document.getElementById('auditBody');
  const ST_MAP = { pending: ['待核查', 'badge-hook'], normal: ['已核查·正常', 'badge-live'], watch: ['重点观察', 'badge-accent'], confirmed: ['确认异常', 'badge-danger'] };

  if (tab === 'raw') {
    const rawLogs = await gm.api('/api/admin/logs?source=jsonl&limit=250');
    body.innerHTML = `
      <div class="card">
        <div class="card-head"><div class="card-title">DfoServer 原始 JSONL 业务记录（只读）</div></div>
        <div class="log-viewer" style="max-height:480px;">${gm.esc((rawLogs?.lines || []).join('\n') || '暂无 JSONL 原始业务记录')}</div>
      </div>
    `;
    return;
  }

  body.innerHTML = `
    <div class="card compact">
      <div class="form-row" style="margin-bottom:10px;">
        <input id="auChar" type="text" placeholder="角色名过滤…" value="${gm.esc(f.character)}" style="width:160px;" />
        <input id="auQ" type="text" placeholder="副本 / 关键字…" value="${gm.esc(f.q)}" style="width:200px;" />
        <select id="auSt" style="width:130px;">
          <option value="all" ${f.reviewStatus === 'all' ? 'selected' : ''}>全部核查状态</option>
          <option value="pending" ${f.reviewStatus === 'pending' ? 'selected' : ''}>待核查</option>
          <option value="normal" ${f.reviewStatus === 'normal' ? 'selected' : ''}>已核查·正常</option>
          <option value="watch" ${f.reviewStatus === 'watch' ? 'selected' : ''}>重点观察</option>
          <option value="confirmed" ${f.reviewStatus === 'confirmed' ? 'selected' : ''}>确认异常</option>
        </select>
        <button class="btn btn-sm btn-primary" id="btnAuSearch">查询</button>
        <span class="card-hint mono" style="margin-left:auto;">当前规则：≥${rules.minClearMs}ms / ${rules.fastClearAction} · 频控 ${rules.freqMaxRuns}局/${rules.freqWindowMinutes}分</span>
      </div>
      <div class="table-wrap" style="max-height:440px;">
        <table>
          <thead><tr><th>#</th><th>时间</th><th>角色</th><th>副本</th><th>耗时</th><th>触发动作</th><th>核查状态</th><th>备注</th><th style="width:76px;">操作</th></tr></thead>
          <tbody>
            ${items.length === 0 ? `<tr><td colspan="9" style="text-align:center;color:var(--text-3);padding:26px;">当前筛选条件下暂无异常副本记录</td></tr>` :
              items.map((it, idx) => {
                const [lbl, cls] = ST_MAP[it.reviewStatus] || ST_MAP.pending;
                return `
                  <tr>
                    <td class="mono">${it.index}</td>
                    <td class="mono" style="white-space:nowrap;">${gm.esc(it.time || '—')}</td>
                    <td><strong>${gm.esc(it.character)}</strong></td>
                    <td class="mono">${gm.esc(it.dungeon)}</td>
                    <td class="mono">${gm.esc(it.elapsed)}</td>
                    <td><span class="badge badge-muted">${gm.esc(it.action)}</span></td>
                    <td><span class="badge ${cls}">${lbl}</span></td>
                    <td style="color:var(--text-2);max-width:180px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${gm.esc(it.note || '—')}</td>
                    <td><button class="btn btn-xs btn-primary" data-au-det="${idx}">核查</button></td>
                  </tr>
                `;
              }).join('')}
          </tbody>
        </table>
      </div>
    </div>
  `;
  document.getElementById('btnAuSearch').onclick = () => {
    f.character = document.getElementById('auChar').value.trim();
    f.q = document.getElementById('auQ').value.trim();
    f.reviewStatus = document.getElementById('auSt').value;
    window.renderDungeonAuditModule(box, gm);
  };
  body.querySelectorAll('[data-au-det]').forEach(b => {
    b.onclick = () => {
      const it = items[Number(b.dataset.auDet)];
      gm.openDrawer(`本局副本核查 · #${it.id}`, `${it.character} / ${it.dungeon}`, `
        <div class="field"><label class="field-label">原始记录快照</label><div class="log-viewer" style="max-height:160px;">${gm.esc(it.raw)}</div></div>
        <div class="field"><label class="field-label">人工核查备注</label><textarea id="auNote" rows="3" placeholder="记录核查依据或处理说明…">${gm.esc(it.note || '')}</textarea></div>
        <div class="card-hint" style="margin-bottom:10px;">上次核查：${it.reviewer ? `${gm.esc(it.reviewer)} · ${gm.fmtTime(it.updatedAt)} (rev ${it.revision})` : '尚未核查'}</div>
        <div class="form-row">
          <button class="btn btn-sm btn-success" data-mark-st="normal">标记为正常</button>
          <button class="btn btn-sm btn-active" data-mark-st="watch">标记为重点观察</button>
          <button class="btn btn-sm btn-danger" data-mark-st="confirmed">标记为确认异常</button>
        </div>
      `);
      document.querySelectorAll('[data-mark-st]').forEach(mb => {
        mb.onclick = async () => {
          const st = mb.dataset.markSt;
          const note = document.getElementById('auNote').value.trim();
          const res = await gm.api('/api/admin/dungeon-runs/review', { method: 'POST', body: JSON.stringify({ runKey: it.id, status: st, note }) });
          if (res?.ok) { gm.toast('核查结果已保存', true); gm.closeDrawer(); window.renderDungeonAuditModule(box, gm); }
        };
      });
    };
  });
};

// =========================================================================
// 模块 6：CDK 与口令码（CDK 批次 / 口令码 / 兑换记录 + 编辑删除作废导出 + 失败补发）
// =========================================================================
window.renderCdkModule = async function (box, gm) {
  const res = await gm.api('/api/admin/cdks');
  const camps = res?.campaigns || [];
  const reds = res?.redemptions || [];
  const tab = gm.state.cdkTab || 'single_cdk';
  const q = (gm.state.cdkSearch || '').trim().toLowerCase();
  const stF = gm.state.cdkStatus || 'all';

  box.innerHTML = `
    <div class="page-head">
      <div><h2>CDK 与口令码</h2><div class="page-sub">制作一次性 CDK 批次与共享口令码；支持特权卡天数、导出 TXT/CSV 与失败兑换一键补发。玩家游戏内输入 <code>/cdk 兑换码</code> 秒领。</div></div>
      <div class="page-actions">
        <button class="btn btn-sm btn-primary" id="btnNewCdkBatch">+ 制作 CDK 批次</button>
        <button class="btn btn-sm" id="btnNewWordCode">+ 制作共享口令码</button>
      </div>
    </div>
    <div class="tab-strip">
      <button class="tab-btn ${tab === 'single_cdk' ? 'active' : ''}" data-ctab="single_cdk">CDK 批次 (${camps.filter(c => c.mode === 'single_cdk').length})</button>
      <button class="tab-btn ${tab === 'word_code' ? 'active' : ''}" data-ctab="word_code">口令码 (${camps.filter(c => c.mode === 'word_code').length})</button>
      <button class="tab-btn ${tab === 'redemptions' ? 'active' : ''}" data-ctab="redemptions">兑换记录 (${reds.length})</button>
    </div>
    <div id="cdkBody"></div>
  `;
  box.querySelectorAll('[data-ctab]').forEach(b => { b.onclick = () => { gm.state.cdkTab = b.dataset.ctab; window.renderCdkModule(box, gm); }; });

  const openCdkEditor = (mode, existing = null) => {
    const draftItems = existing ? JSON.parse(existing.itemsJson || '[]') : [];
    const expStr = existing?.expiresAt ? new Date(existing.expiresAt * 1000).toISOString().slice(0, 16) : '';
    const renderForm = () => {
      gm.openModal(existing ? `编辑活动 · ${existing.name}` : (mode === 'single_cdk' ? '制作一次性 CDK 批次' : '制作全服共享口令码'), `
        <div class="grid-2">
          <div class="field"><label class="field-label">批次 / 活动名称</label><input id="ckName" type="text" value="${gm.esc(existing?.name || (mode === 'single_cdk' ? '专属福利批次' : '开服共享口令'))}" /></div>
          ${!existing && mode === 'word_code' ? `<div class="field"><label class="field-label">口令文字（如 DNF95VIP）</label><input id="ckWord" type="text" class="mono" placeholder="DNF95VIP" /></div>` : ''}
          ${!existing && mode === 'single_cdk' ? `<div class="field"><label class="field-label">批量生成数量 (1–1000)</label><input id="ckGen" type="number" min="1" max="1000" value="20" /></div>` : ''}
          <div class="field"><label class="field-label">每账号限领次数</label><input id="ckMaxA" type="number" min="1" value="${existing?.maxPerAccount ?? 1}" /></div>
          <div class="field"><label class="field-label">全服总上限 (0 不限)</label><input id="ckMaxT" type="number" min="0" value="${existing?.maxTotal ?? 0}" /></div>
          <div class="field"><label class="field-label">到期时间（留空永不过期）</label><input id="ckExp" type="datetime-local" value="${expStr}" /></div>
          <div class="field"><label class="field-label">金币</label><input id="ckGold" type="number" min="0" value="${existing?.gold ?? 0}" /></div>
          <div class="field"><label class="field-label">点券</label><input id="ckCera" type="number" min="0" value="${existing?.cera ?? 10000}" /></div>
          <div class="field"><label class="field-label">代币券</label><input id="ckTok" type="number" min="0" value="${existing?.tokenCera ?? 0}" /></div>
          <div class="field"><label class="field-label" style="color:var(--amber);">开通/续期特权卡天数 (0不开通)</label><input id="ckPriv" type="number" min="0" value="${existing?.privilegeDays ?? 0}" /></div>
        </div>
        <div class="card card-alt compact" style="margin-top:6px;">
          <div class="card-head" style="margin-bottom:6px;">
            <div class="card-title">附带道具 (${draftItems.length} / 20)</div>
            <button type="button" class="btn btn-xs" id="btnCkAddIt">+ 从 PVF 添加道具</button>
          </div>
          <div id="ckItemsWrap" class="form-row">
            ${draftItems.length === 0 ? '<span class="card-hint">无道具附件</span>' :
              draftItems.map((it, i) => `<span class="badge badge-accent">${gm.esc(it.name || '#' + it.itemId)} ×${it.count}${it.upgrade ? ' +' + it.upgrade : ''} <a href="#" data-ck-rm="${i}" style="color:var(--rose);text-decoration:none;margin-left:3px;">✕</a></span>`).join('')}
          </div>
        </div>
      `, async () => {
        const expRaw = document.getElementById('ckExp').value;
        const payload = {
          name: document.getElementById('ckName').value.trim() || '福利活动',
          mode,
          wordCode: document.getElementById('ckWord')?.value.trim() || null,
          generateCount: Number(document.getElementById('ckGen')?.value) || 20,
          maxPerAccount: Number(document.getElementById('ckMaxA').value) || 1,
          maxTotal: Number(document.getElementById('ckMaxT').value) || 0,
          expiresAt: expRaw ? Math.floor(new Date(expRaw).getTime() / 1000) : null,
          gold: Number(document.getElementById('ckGold').value) || 0,
          cera: Number(document.getElementById('ckCera').value) || 0,
          tokenCera: Number(document.getElementById('ckTok').value) || 0,
          privilegeDays: Number(document.getElementById('ckPriv').value) || 0,
          items: draftItems
        };
        const r = existing
          ? await gm.api('/api/admin/cdks/' + existing.id, { method: 'PUT', body: JSON.stringify(payload) })
          : await gm.api('/api/admin/cdks', { method: 'POST', body: JSON.stringify(payload) });
        if (r?.ok) {
          gm.closeModal();
          gm.toast(existing ? '活动配置已更新' : `创建成功（${r.codes?.length ?? 1} 个码）`, true);
          if (!existing && r.codes?.length) {
            gm.openModal('已生成兑换码', `<textarea rows="10" class="mono">${gm.esc(r.codes.join('\n'))}</textarea>`, null);
          }
          window.renderCdkModule(box, gm);
        } else gm.toast(r?.error || '操作失败', false);
      }, existing ? '保存修改' : '确认生成', true);

      document.getElementById('btnCkAddIt').onclick = () => {
        gm.openItemPickerModal(item => {
          const cnt = Number(prompt(`输入【${item.name}】数量：`, '1')) || 1;
          const up = Number(prompt('强化等级 (0–31，默认 0)：', '0')) || 0;
          draftItems.push({ itemId: item.id, count: cnt, upgrade: up, refine: 0, name: item.name });
          renderForm();
        });
      };
      document.querySelectorAll('[data-ck-rm]').forEach(a => {
        a.onclick = e => { e.preventDefault(); draftItems.splice(Number(a.dataset.ckRm), 1); renderForm(); };
      });
    };
    renderForm();
  };

  document.getElementById('btnNewCdkBatch').onclick = () => openCdkEditor('single_cdk');
  document.getElementById('btnNewWordCode').onclick = () => openCdkEditor('word_code');

  const body = document.getElementById('cdkBody');
  if (tab === 'redemptions') {
    const filteredReds = reds.filter(r => !q || r.account.toLowerCase().includes(q) || r.characterName.toLowerCase().includes(q) || r.code.toLowerCase().includes(q) || (r.campaignName || '').toLowerCase().includes(q));
    body.innerHTML = `
      <div class="card compact">
        <div class="form-row" style="margin-bottom:8px;">
          <input id="ckQ" type="text" placeholder="搜索账号 / 角色 / 兑换码 / 活动名…" value="${gm.esc(gm.state.cdkSearch || '')}" style="max-width:280px;" />
          <button class="btn btn-sm" id="btnCkFilter">筛选</button>
        </div>
        <div class="table-wrap" style="max-height:460px;">
          <table>
            <thead><tr><th>兑换时间</th><th>兑换码</th><th>账号 / 角色</th><th>所属活动</th><th>投递状态</th><th>明细</th><th style="width:92px;">操作</th></tr></thead>
            <tbody>
              ${filteredReds.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:22px;">暂无兑换记录</td></tr>` :
                filteredReds.map(r => `
                  <tr>
                    <td class="mono" style="white-space:nowrap;">${gm.fmtTime(r.createdAt)}</td>
                    <td class="mono" style="font-weight:600;">${gm.esc(r.code)}</td>
                    <td><strong>${gm.esc(r.characterName)}</strong> <span class="item-id">${gm.esc(r.account)}</span></td>
                    <td>${gm.esc(r.campaignName)}</td>
                    <td><span class="badge ${r.deliveryStatus === 'delivered' ? 'badge-live' : 'badge-danger'}">${r.deliveryStatus === 'delivered' ? '已发放到账' : gm.esc(r.deliveryStatus)}</span></td>
                    <td style="color:var(--text-2);font-size:11.5px;">${gm.esc(r.deliveryDetail || 'OK')}</td>
                    <td>${r.deliveryStatus !== 'delivered' ? `<button class="btn btn-xs btn-primary" data-ck-retry="${r.id}">核对补发</button>` : '—'}</td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnCkFilter').onclick = () => { gm.state.cdkSearch = document.getElementById('ckQ').value; window.renderCdkModule(box, gm); };
    body.querySelectorAll('[data-ck-retry]').forEach(b => {
      b.onclick = async () => {
        const res = await gm.api(`/api/admin/cdks/redemptions/${b.dataset.ckRetry}/retry`, { method: 'POST' });
        gm.toast(res?.message || res?.error || '完成', !!res?.ok);
        window.renderCdkModule(box, gm);
      };
    });
    return;
  }

  // single_cdk or word_code list
  const list = camps.filter(c => c.mode === tab).filter(c => {
    if (stF === 'enabled' && !c.enabled) return false;
    if (stF === 'disabled' && c.enabled) return false;
    if (q && !c.name.toLowerCase().includes(q) && !(c.wordCode || '').toLowerCase().includes(q)) return false;
    return true;
  });

  body.innerHTML = `
    <div class="card compact">
      <div class="form-row" style="margin-bottom:8px;">
        <input id="ckQ" type="text" placeholder="搜索名称 / 口令…" value="${gm.esc(gm.state.cdkSearch || '')}" style="max-width:220px;" />
        <select id="ckSt" style="width:120px;">
          <option value="all" ${stF === 'all' ? 'selected' : ''}>全部状态</option>
          <option value="enabled" ${stF === 'enabled' ? 'selected' : ''}>启用中</option>
          <option value="disabled" ${stF === 'disabled' ? 'selected' : ''}>已停用</option>
        </select>
        <button class="btn btn-sm" id="btnCkFilter">筛选</button>
      </div>
      <div class="table-wrap" style="max-height:460px;">
        <table>
          <thead><tr><th>活动名称</th>${tab === 'word_code' ? '<th>口令码</th>' : ''}<th>奖励内容</th><th>已领 / 上限</th><th>有效期</th><th>状态</th><th style="width:270px;">管理</th></tr></thead>
          <tbody>
            ${list.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:24px;">暂无记录</td></tr>` :
              list.map(c => {
                const itCount = JSON.parse(c.itemsJson || '[]').length;
                return `
                  <tr>
                    <td><strong>${gm.esc(c.name)}</strong></td>
                    ${tab === 'word_code' ? `<td class="mono"><span class="badge badge-accent">${gm.esc(c.wordCode)}</span></td>` : ''}
                    <td style="font-size:11.5px;">
                      ${c.privilegeDays > 0 ? `<span class="badge badge-hook">特权+${c.privilegeDays}天</span> ` : ''}
                      ${c.cera > 0 ? `点券 ${c.cera} ` : ''}${c.tokenCera > 0 ? `代币券 ${c.tokenCera} ` : ''}${c.gold > 0 ? `金币 ${c.gold} ` : ''}${itCount > 0 ? `附件 ${itCount}项` : ''}
                    </td>
                    <td class="mono">${c.redeemedCount} / ${c.maxTotal || '不限'}</td>
                    <td class="mono" style="font-size:11px;">${c.expiresAt ? gm.fmtTime(c.expiresAt) : '长期'}</td>
                    <td><span class="badge ${c.enabled ? 'badge-live' : 'badge-muted'}">${c.enabled ? '启用中' : '已停用'}</span></td>
                    <td>
                      <div class="form-row" style="gap:4px;">
                        ${tab === 'single_cdk' ? `<button class="btn btn-xs" data-ck-codes="${c.id}" data-ck-name="${gm.esc(c.name)}">明细/作废</button>` : ''}
                        <button class="btn btn-xs" data-ck-edit="${c.id}">编辑</button>
                        <button class="btn btn-xs" data-ck-exp="${c.id}">导出CSV</button>
                        <button class="btn btn-xs" data-ck-tog="${c.id}" data-dis="${c.enabled ? '1' : '0'}">${c.enabled ? '停用' : '启用'}</button>
                        <button class="btn btn-xs btn-danger" data-ck-del="${c.id}">删除</button>
                      </div>
                    </td>
                  </tr>
                `;
              }).join('')}
          </tbody>
        </table>
      </div>
    </div>
  `;
  document.getElementById('btnCkFilter').onclick = () => { gm.state.cdkSearch = document.getElementById('ckQ').value; gm.state.cdkStatus = document.getElementById('ckSt').value; window.renderCdkModule(box, gm); };
  body.querySelectorAll('[data-ck-edit]').forEach(b => {
    b.onclick = () => { const c = camps.find(x => x.id === Number(b.dataset.ckEdit)); if (c) openCdkEditor(c.mode, c); };
  });
  body.querySelectorAll('[data-ck-exp]').forEach(b => {
    b.onclick = () => { window.open(`/api/admin/cdks/${b.dataset.ckExp}/export?format=csv`, '_blank'); };
  });
  body.querySelectorAll('[data-ck-tog]').forEach(b => {
    b.onclick = async () => { await gm.api(`/api/admin/cdks/${b.dataset.ckTog}/toggle`, { method: 'POST', body: JSON.stringify({ disabled: b.dataset.dis === '1' }) }); window.renderCdkModule(box, gm); };
  });
  body.querySelectorAll('[data-ck-del]').forEach(b => {
    b.onclick = async () => { if (!confirm('确认删除该活动及其未使用 CDK？历史兑换流水会保留。')) return; await gm.api('/api/admin/cdks/' + b.dataset.ckDel, { method: 'DELETE' }); window.renderCdkModule(box, gm); };
  });
  body.querySelectorAll('[data-ck-codes]').forEach(b => {
    b.onclick = async () => {
      const cid = b.dataset.ckCodes, cname = b.dataset.ckName;
      const r = await gm.api(`/api/admin/cdks/${cid}/codes`);
      const codes = r?.codes || [];
      gm.openDrawer(`批次兑换码 · ${cname}`, `共 ${codes.length} 个码`, `
        <div class="form-row" style="margin-bottom:10px;">
          <a class="btn btn-xs" href="/api/admin/cdks/${cid}/export?format=txt" target="_blank">导出 TXT</a>
          <a class="btn btn-xs" href="/api/admin/cdks/${cid}/export?format=csv" target="_blank">导出 CSV</a>
        </div>
        <div class="table-wrap" style="max-height:calc(100vh - 170px);">
          <table>
            <thead><tr><th>兑换码</th><th>状态 / 使用者</th><th style="width:72px;">操作</th></tr></thead>
            <tbody>
              ${codes.map(x => `
                <tr>
                  <td class="mono">${gm.esc(x.code)}</td>
                  <td>${x.usedByAccount ? `<span class="badge ${x.usedByAccount === '[REVOKED]' ? 'badge-danger' : 'badge-muted'}">${gm.esc(x.usedByAccount)} / ${gm.esc(x.usedCharacter || '')}</span>` : '<span class="badge badge-live">未使用</span>'}</td>
                  <td>${!x.usedByAccount ? `<button class="btn btn-xs btn-danger" data-rev-code="${gm.esc(x.code)}">作废</button>` : '—'}</td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
      `);
      document.querySelectorAll('[data-rev-code]').forEach(rb => {
        rb.onclick = async () => {
          const rr = await gm.api(`/api/admin/cdks/${cid}/codes/${encodeURIComponent(rb.dataset.revCode)}/revoke`, { method: 'POST' });
          gm.toast(rr?.ok ? '已作废该 CDK' : (rr?.error || '作废失败'), !!rr?.ok);
          if (rr?.ok) { gm.closeDrawer(); window.renderCdkModule(box, gm); }
        };
      });
    };
  });
};

// =========================================================================
// 模块 7：GM 操作记录（分类筛选 + 分页 + 详情抽屉 + 封禁管理）
// =========================================================================
window.renderOpLogModule = async function (box, gm) {
  const cat = gm.state.opCategory || 'all';
  const f = gm.state.opFilter || { account: '', q: '', ok: '', page: 1 };
  gm.state.opFilter = f;

  box.innerHTML = `
    <div class="page-head">
      <div><h2>GM 操作记录</h2><div class="page-sub">按类别追溯账号充值、单独/在线发邮件、CDK 与配置变更；统一管理账号与 IP 封禁列表。</div></div>
    </div>
    <div class="tab-strip">
      ${[['all','全部 GM 操作'],['recharge','账号充值'],['mail_single','单独发送邮件'],['mail_online','发送在线邮件'],['cdk','CDK / 注册码'],['ban','封禁管理']].map(([k, lbl]) => `
        <button class="tab-btn ${cat === k ? 'active' : ''}" data-opcat="${k}">${lbl}</button>
      `).join('')}
    </div>
    <div id="opBody"></div>
  `;
  box.querySelectorAll('[data-opcat]').forEach(b => { b.onclick = () => { gm.state.opCategory = b.dataset.opcat; f.page = 1; window.renderOpLogModule(box, gm); }; });
  const body = document.getElementById('opBody');

  if (cat === 'ban') {
    const banRes = await gm.api('/api/admin/bans');
    const bans = banRes?.bans || [];
    body.innerHTML = `
      <div class="card">
        <div class="card-head">
          <div class="card-title">账号 / IP 封禁管理 (${bans.length})</div>
          <div class="form-row">
            <select id="bType" style="width:90px;"><option value="account">账号</option><option value="ip">IP</option></select>
            <input id="bVal" type="text" placeholder="账号或 IP" style="width:150px;" />
            <input id="bHours" type="number" placeholder="小时(空=永久)" style="width:120px;" />
            <input id="bReason" type="text" placeholder="封禁原因" style="width:160px;" />
            <button class="btn btn-sm btn-danger" id="btnAddBan">立即封禁</button>
          </div>
        </div>
        <div class="table-wrap" style="max-height:440px;">
          <table>
            <thead><tr><th>类型</th><th>封禁对象</th><th>原因</th><th>到期时间</th><th>操作人</th><th>状态</th><th style="width:76px;">操作</th></tr></thead>
            <tbody>
              ${bans.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:20px;">暂无封禁记录</td></tr>` :
                bans.map(b => `
                  <tr>
                    <td><span class="badge badge-muted">${gm.esc(b.targetType)}</span></td>
                    <td class="mono"><strong>${gm.esc(b.targetValue)}</strong></td>
                    <td>${gm.esc(b.reason || '—')}</td>
                    <td class="mono">${b.expiresAt ? gm.fmtTime(b.expiresAt) : '永久'}</td>
                    <td>${gm.esc(b.createdBy)}</td>
                    <td><span class="badge ${b.revokedAt ? 'badge-muted' : 'badge-danger'}">${b.revokedAt ? '已解封' : '封禁中'}</span></td>
                    <td>${b.revokedAt ? '—' : `<button class="btn btn-xs" data-unban="${b.id}">解封</button>`}</td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnAddBan').onclick = async () => {
      const targetValue = document.getElementById('bVal').value.trim();
      if (!targetValue) return gm.toast('请输入封禁目标', false);
      const hrs = document.getElementById('bHours').value.trim();
      await gm.api('/api/admin/bans', {
        method: 'POST',
        body: JSON.stringify({ targetType: document.getElementById('bType').value, targetValue, reason: document.getElementById('bReason').value.trim() || '违规封禁', durationHours: hrs ? Number(hrs) : null })
      });
      gm.toast('封禁已生效', true);
      window.renderOpLogModule(box, gm);
    };
    body.querySelectorAll('[data-unban]').forEach(b => {
      b.onclick = async () => { await gm.api(`/api/admin/bans/${b.dataset.unban}/revoke`, { method: 'POST' }); gm.toast('已解封', true); window.renderOpLogModule(box, gm); };
    });
    return;
  }

  const qs = new URLSearchParams({ category: cat, account: f.account, q: f.q, ok: f.ok, page: String(f.page), pageSize: '50' });
  const r = await gm.api('/api/admin/gm-operation-records?' + qs.toString());
  const rows = r?.rows || [];
  const total = r?.total ?? rows.length;
  const maxPage = Math.max(1, Math.ceil(total / 50));

  body.innerHTML = `
    <div class="card compact">
      <div class="form-row" style="margin-bottom:8px;">
        <input id="opAcct" type="text" placeholder="账号 / 角色过滤…" value="${gm.esc(f.account)}" style="width:160px;" />
        <input id="opQ" type="text" placeholder="动作 / 详情关键字…" value="${gm.esc(f.q)}" style="width:190px;" />
        <select id="opOk" style="width:110px;">
          <option value="" ${f.ok === '' ? 'selected' : ''}>全部结果</option>
          <option value="1" ${f.ok === '1' ? 'selected' : ''}>仅成功</option>
          <option value="0" ${f.ok === '0' ? 'selected' : ''}>仅失败</option>
        </select>
        <button class="btn btn-sm btn-primary" id="btnOpSearch">查询</button>
        <button class="btn btn-sm" id="btnOpReset">重置</button>
      </div>
      <div class="table-wrap" style="max-height:420px;">
        <table>
          <thead><tr><th>操作时间</th><th>操作人</th><th>动作</th><th>目标</th><th>详情摘要</th><th>结果</th><th style="width:65px;">详情</th></tr></thead>
          <tbody>
            ${rows.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:22px;">暂无符合条件的记录</td></tr>` :
              rows.map((x, idx) => `
                <tr>
                  <td class="mono" style="white-space:nowrap;">${gm.fmtTime(x.utc)}</td>
                  <td>${gm.esc(x.operator)}</td>
                  <td><code>${gm.esc(x.action)}</code></td>
                  <td class="mono">${gm.esc(x.target)}</td>
                  <td style="color:var(--text-2);max-width:280px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${gm.esc(x.detail)}</td>
                  <td><span class="badge ${x.ok ? 'badge-live' : 'badge-danger'}">${x.ok ? '成功' : '失败'}</span></td>
                  <td><button class="btn btn-xs" data-op-det="${idx}">详情</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
      <div class="table-foot">
        <span>共 ${total} 条记录 · 第 ${f.page} / ${maxPage} 页</span>
        <div class="form-row">
          <button class="btn btn-xs" id="opPrev" ${f.page <= 1 ? 'disabled' : ''}>上一页</button>
          <button class="btn btn-xs" id="opNext" ${f.page >= maxPage ? 'disabled' : ''}>下一页</button>
        </div>
      </div>
    </div>
  `;
  document.getElementById('btnOpSearch').onclick = () => {
    f.account = document.getElementById('opAcct').value.trim();
    f.q = document.getElementById('opQ').value.trim();
    f.ok = document.getElementById('opOk').value;
    f.page = 1;
    window.renderOpLogModule(box, gm);
  };
  document.getElementById('btnOpReset').onclick = () => { gm.state.opFilter = { account: '', q: '', ok: '', page: 1 }; window.renderOpLogModule(box, gm); };
  document.getElementById('opPrev').onclick = () => { f.page--; window.renderOpLogModule(box, gm); };
  document.getElementById('opNext').onclick = () => { f.page++; window.renderOpLogModule(box, gm); };
  body.querySelectorAll('[data-op-det]').forEach(b => {
    b.onclick = () => {
      const x = rows[Number(b.dataset.opDet)];
      gm.openDrawer(`GM 操作详情 #${x.id}`, `${x.action} · ${gm.fmtTime(x.utc)}`, `
        <div class="card card-alt">
          <div class="grid-2">
            <div class="field"><label class="field-label">操作人</label><div>${gm.esc(x.operator)}</div></div>
            <div class="field"><label class="field-label">执行结果</label><div><span class="badge ${x.ok ? 'badge-live' : 'badge-danger'}">${x.ok ? '成功' : '失败'}</span></div></div>
            <div class="field"><label class="field-label">动作类型</label><div><code>${gm.esc(x.action)}</code></div></div>
            <div class="field"><label class="field-label">目标对象</label><div class="mono">${gm.esc(x.target)}</div></div>
          </div>
          <div class="field"><label class="field-label">完整详情快照</label><div class="log-viewer">${gm.esc(x.detail || '—')}</div></div>
        </div>
      `);
    };
  });
};

// =========================================================================
// 「更多角色操作」4 子页高级模态框（常用操作 / 批量解锁 / 背包仓库 / 高级功能）
// =========================================================================
window.openMoreCharOpsModal = function (gm, onRefresh) {
  let tab = 'common';
  const chars = gm.state.workspace?.characters || [];
  const selected = Array.from(gm.state.selectedChars.values());
  const firstSel = selected[0] || null;

  const render = () => {
    let inner = '';
    if (tab === 'common') {
      inner = `
        <div class="info-banner">${firstSel ? `当前首个选中角色：<strong>${gm.esc(firstSel.name)}</strong>（${gm.esc(firstSel.account)}）` : '请先在角色列表勾选至少 1 个角色，或切换至「批量解锁」「高级功能」。'}</div>
        <div class="grid-3">
          <button class="btn" id="moWallet" ${!firstSel ? 'disabled' : ''}>修改资产（货币/金币）</button>
          <button class="btn" id="moSpTp" ${!firstSel ? 'disabled' : ''}>修改 SP / TP</button>
          <button class="btn" id="moJob" ${!firstSel ? 'disabled' : ''}>角色转职觉醒</button>
          <button class="btn" id="moRename" ${!firstSel ? 'disabled' : ''}>角色改名</button>
          <button class="btn" id="moInv" ${!firstSel ? 'disabled' : ''}>查看背包 / 仓库</button>
          <button class="btn" id="moEquip" ${!firstSel ? 'disabled' : ''}>解锁三槽（辅/魔/耳）</button>
          <button class="btn" id="moFatigue" ${!firstSel ? 'disabled' : ''}>填满疲劳蓄电池</button>
          <button class="btn" id="moWeekly" ${!firstSel ? 'disabled' : ''}>重置账号周常/副本/奖励次数</button>
          <button class="btn" id="moNpc" ${!firstSel ? 'disabled' : ''}>NPC 好感度一键拉满</button>
        </div>
      `;
    } else if (tab === 'unlock') {
      inner = `
        <div class="info-banner">对下方勾选的角色批量执行辅助装备/魔法石/耳环三槽解锁（<code>flags=19</code>）；若角色在线将自动先强制小退后提交。已选 <strong>${selected.length}</strong> 个角色。</div>
        <div class="table-wrap" style="max-height:240px;margin-bottom:10px;">
          <table>
            <thead><tr><th>账号</th><th>角色名</th></tr></thead>
            <tbody>
              ${selected.length === 0 ? `<tr><td colspan="2" style="text-align:center;color:var(--text-3);padding:18px;">请先在角色列表勾选目标角色</td></tr>` :
                selected.map(t => `<tr><td class="mono">${gm.esc(t.account)}</td><td><strong>${gm.esc(t.name)}</strong></td></tr>`).join('')}
            </tbody>
          </table>
        </div>
        <div id="buResult" class="log-viewer hidden" style="max-height:140px;margin-bottom:10px;"></div>
        <button class="btn btn-primary" id="btnRunBatchUnlock" ${selected.length === 0 ? 'disabled' : ''}>立即批量解锁 (${selected.length} 人)</button>
      `;
    } else if (tab === 'inventory') {
      inner = `
        <div class="grid-2" style="margin-bottom:10px;">
          <div class="field"><label class="field-label">账号名</label><input id="miAcct" type="text" value="${gm.esc(firstSel?.account || '')}" /></div>
          <div class="field"><label class="field-label">角色名</label><input id="miChar" type="text" value="${gm.esc(firstSel?.name || '')}" /></div>
        </div>
        <button class="btn btn-primary" id="btnOpenInvFromModal">打开实时背包 / 仓库抽屉</button>
      `;
    } else {
      inner = `
        <div class="card card-alt">
          <div class="card-title" style="margin-bottom:6px;">全服紧急连接管理</div>
          <div class="card-hint" style="margin-bottom:10px;">将当前所有在线玩家强制断开游戏连接（常用于停服维护前清场）。</div>
          <button class="btn btn-danger btn-sm" id="btnKickAllPlayers">一键踢全服在线玩家下线</button>
        </div>
        <div class="card card-alt">
          <div class="card-title" style="margin-bottom:6px;">快速跳转全服高级工具</div>
          <div class="form-row">
            <button class="btn btn-sm" data-go-set="client_channel:channel-policy">频道策略</button>
            <button class="btn btn-sm" data-go-set="power_rank:">战力排行榜</button>
            <button class="btn btn-sm" data-go-set="abyss_rank:">深渊排行榜</button>
            <button class="btn btn-sm" data-go-set="helper_sell:dlls">DLL 白名单</button>
          </div>
        </div>
      `;
    }

    gm.openModal('更多角色与高级操作', `
      <div class="tab-strip">
        <button class="tab-btn ${tab === 'common' ? 'active' : ''}" data-mt="common">常用操作</button>
        <button class="tab-btn ${tab === 'unlock' ? 'active' : ''}" data-mt="unlock">批量解锁</button>
        <button class="tab-btn ${tab === 'inventory' ? 'active' : ''}" data-mt="inventory">背包 / 仓库</button>
        <button class="tab-btn ${tab === 'advanced' ? 'active' : ''}" data-mt="advanced">高级功能</button>
      </div>
      ${inner}
    `, null, '关闭', true);

    document.querySelectorAll('[data-mt]').forEach(b => { b.onclick = () => { tab = b.dataset.mt; render(); }; });
    if (tab === 'common' && firstSel) {
      const fullCh = chars.find(c => c.account === firstSel.account && c.name === firstSel.name) || firstSel;
      document.getElementById('moWallet').onclick = () => { gm.closeModal(); gm.openCharAction(fullCh, 'wallet'); };
      document.getElementById('moSpTp').onclick = () => { gm.closeModal(); gm.openCharAction(fullCh, 'sptp'); };
      document.getElementById('moJob').onclick = () => { gm.closeModal(); gm.openCharAction(fullCh, 'job'); };
      document.getElementById('moRename').onclick = () => { gm.closeModal(); gm.openCharAction(fullCh, 'rename'); };
      document.getElementById('moInv').onclick = () => { gm.closeModal(); window.openInventoryDrawer(fullCh.account, fullCh.name, fullCh.id, gm); };
      document.getElementById('moEquip').onclick = async () => {
        const r = await gm.api('/api/admin/gm/equip-slots', { method: 'POST', body: JSON.stringify({ account: fullCh.account, name: fullCh.name, flags: 19, returnFirst: true, confirm: true }) });
        gm.toast(r?.ok ? '三槽已解锁' : (r?.error || '失败'), !!r?.ok);
      };
      document.getElementById('moFatigue').onclick = async () => {
        const r = await gm.api('/api/admin/gm/fatigue-battery-fill', { method: 'POST', body: JSON.stringify({ account: fullCh.account, confirm: true }) });
        gm.toast(r?.ok ? '已填满疲劳蓄电池' : (r?.error || '失败'), !!r?.ok);
      };
      document.getElementById('moWeekly').onclick = async () => {
        await gm.api('/api/admin/gm/weekly-entry-reset', { method: 'POST', body: JSON.stringify({ account: fullCh.account, confirm: true }) });
        await gm.api('/api/admin/gm/dungeon-limit-reset', { method: 'POST', body: JSON.stringify({ account: fullCh.account, confirm: true }) });
        await gm.api('/api/admin/gm/reward-limit-reset', { method: 'POST', body: JSON.stringify({ account: fullCh.account, confirm: true }) });
        gm.toast(`已重置账号 ${fullCh.account} 的周常/副本/奖励次数`, true);
      };
      document.getElementById('moNpc').onclick = async () => {
        const r = await gm.api('/api/admin/gm/npc-favor-max', { method: 'POST', body: JSON.stringify({ account: fullCh.account, name: fullCh.name, confirm: true }) });
        gm.toast(r?.ok ? 'NPC 好感度已拉满' : (r?.error || '失败'), !!r?.ok);
      };
    }
    if (tab === 'unlock') {
      document.getElementById('btnRunBatchUnlock').onclick = async () => {
        const r = await gm.api('/api/admin/gm-unlock-batch', { method: 'POST', body: JSON.stringify({ targets: selected, flags: 19, returnFirst: true }) });
        const boxEl = document.getElementById('buResult');
        boxEl.classList.remove('hidden');
        boxEl.textContent = (r?.results || []).map(x => `${x.account}/${x.name}: ${x.ok ? 'OK' : x.detail}`).join('\n');
        gm.toast(r?.ok ? `批量解锁完成：${r.succeeded}/${r.total}` : (r?.error || '失败'), !!r?.ok);
      };
    }
    if (tab === 'inventory') {
      document.getElementById('btnOpenInvFromModal').onclick = () => {
        const a = document.getElementById('miAcct').value.trim(), c = document.getElementById('miChar').value.trim();
        if (!a || !c) return gm.toast('请输入账号名和角色名', false);
        gm.closeModal();
        window.openInventoryDrawer(a, c, 0, gm);
      };
    }
    if (tab === 'advanced') {
      document.getElementById('btnKickAllPlayers').onclick = async () => {
        if (!confirm('确认强制断开当前所有在线玩家的连接？')) return;
        const r = await gm.api('/api/admin/gm-kick-all', { method: 'POST' });
        gm.toast(r?.message || r?.error || '完成', !!r?.ok);
        if (onRefresh) onRefresh();
      };
      document.querySelectorAll('[data-go-set]').forEach(b => {
        b.onclick = () => {
          const [s, st] = b.dataset.goSet.split(':');
          gm.closeModal();
          gm.state.page = 'settings'; gm.state.settingsSub = s; gm.state.settingsSubTab = st || null;
          gm.renderCurrentPage();
        };
      });
    }
  };
  render();
};
