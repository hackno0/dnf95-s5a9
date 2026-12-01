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

  const JOB_NAMES = ['男鬼剑','女格斗','男神枪','女魔法','男圣职','女神枪','暗夜使者','男格斗','男魔法','黑暗武士','缔造者','女鬼剑','守护者','魔枪士','女圣职','枪剑士'];

  const state = {
    page: 'accounts',
    username: 'admin',
    settingsSub: 'helper_sell',
    opsRulesCache: null,
    abyssWeek: '',
    // 账号管理状态
    acctQuery: '',
    charQuery: '',
    sameIpOnly: false,
    charViewMode: 'all', // online | all
    filterByAccount: null,
    selectedChars: new Map(), // key: "acct/name" -> {account, name}
    workspace: null,
    // 物品检索与邮件附件篮（0..20）
    itemQuery: '',
    itemKind: '',
    itemResults: [],
    pickedItem: null,
    mailBasket: [],
    mailTitle: '管理员礼物',
    mailBody: '你好勇士，这是为你准备的礼物，祝你游戏愉快！',
    mailGold: 0,
    sessionLogs: [],
    // 活动排期状态
    actTab: 'schedules',
    editingActivity: null,
    // CDK 附件篮
    cdkItems: []
  };

  function esc(s) {
    return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  function fmtTime(sec) {
    if (!sec) return '-';
    const d = new Date(sec * 1000);
    const p = n => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
  }

  function toast(msg, ok = true) {
    const wrap = document.getElementById('toastWrap');
    const div = document.createElement('div');
    div.className = 'toast ' + (ok ? 'ok' : 'err');
    div.textContent = msg;
    wrap.appendChild(div);
    setTimeout(() => div.remove(), 3600);
  }

  function logOp(line) {
    const ts = new Date().toTimeString().slice(0, 8);
    state.sessionLogs.unshift(`[${ts}] ${line}`);
    if (state.sessionLogs.length > 80) state.sessionLogs.pop();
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

  let modalConfirmCb = null;
  function openModal(title, bodyHtml, onConfirm, confirmLabel = '确认') {
    document.getElementById('modalTitle').textContent = title;
    document.getElementById('modalBody').innerHTML = bodyHtml;
    const foot = document.getElementById('modalFoot');
    modalConfirmCb = onConfirm || null;
    foot.innerHTML = onConfirm
      ? `<button class="btn" id="mCancelBtn">取消</button><button class="btn btn-primary" id="mOkBtn">${esc(confirmLabel)}</button>`
      : `<button class="btn btn-primary" id="mCancelBtn">关闭</button>`;
    document.getElementById('mCancelBtn').onclick = closeModal;
    if (onConfirm) document.getElementById('mOkBtn').onclick = () => modalConfirmCb && modalConfirmCb();
    document.getElementById('modalMask').classList.add('show');
  }

  function closeModal() {
    document.getElementById('modalMask').classList.remove('show');
    modalConfirmCb = null;
  }

  // 通用 PVF 物品选择弹窗（特权卡每日道具 / 活动排期附件 / CDK 附件共用）
  function openItemPickerModal(onPick) {
    openModal('从服务端 PVF 检索并选择物品', `
      <div class="form-row" style="margin-bottom:10px;">
        <input id="pickQ" type="text" placeholder="输入物品名或 ID（如 疲劳药 / 异界徽章 / 龙袍 / 840266003）" />
        <button class="btn btn-primary" id="btnPickSearch">搜索</button>
      </div>
      <div id="pickList" style="max-height:360px;overflow-y:auto;border:1px solid var(--border);border-radius:6px;"></div>
    `, null);
    const runSearch = async () => {
      const q = document.getElementById('pickQ').value.trim();
      const res = await api('/api/admin/catalog/search?pageSize=40&q=' + encodeURIComponent(q));
      const items = res?.items || [];
      const list = document.getElementById('pickList');
      list.innerHTML = items.length === 0 ? `<div style="padding:18px;text-align:center;color:var(--text-dim);">无匹配物品</div>` :
        items.map((it, idx) => `
          <div class="item-row" data-pick-i="${idx}">
            <img class="item-icon" src="/api/admin/catalog/icon/${it.id}" onerror="this.style.visibility='hidden'" />
            <div class="item-name">${esc(it.name)}</div>
            <div class="item-id">${it.id}</div>
            <button class="btn btn-sm btn-primary">选择</button>
          </div>
        `).join('');
      list.querySelectorAll('[data-pick-i]').forEach(row => {
        row.onclick = () => {
          const picked = items[Number(row.dataset.pickI)];
          closeModal();
          onPick(picked);
        };
      });
    };
    document.getElementById('btnPickSearch').onclick = runSearch;
    document.getElementById('pickQ').onkeydown = e => { if (e.key === 'Enter') runSearch(); };
    runSearch();
  }

  const gm = { state, esc, fmtTime, toast, logOp, api, openModal, closeModal, openItemPickerModal };

  function showLogin() {
    document.getElementById('loginMask').classList.remove('hidden');
    document.getElementById('appShell').classList.add('hidden');
  }

  function showApp(username) {
    state.username = username || 'admin';
    document.getElementById('connMeta').textContent = `服主管理员 · ${state.username}`;
    document.getElementById('endpointBadge').textContent = location.origin;
    document.getElementById('loginMask').classList.add('hidden');
    document.getElementById('appShell').classList.remove('hidden');
    refreshHealth();
    renderCurrentPage();
  }

  async function refreshHealth() {
    const ov = await api('/api/admin/overview');
    const dot = document.getElementById('connDot');
    const txt = document.getElementById('connText');
    if (ov && ov.gameReachable) {
      dot.className = 'dot green';
      txt.textContent = `管理连接正常 · 在线 ${ov.gameStatus?.online ?? 0}`;
    } else {
      dot.className = 'dot red';
      txt.textContent = '游戏服务端未连接';
    }
  }

  async function renderCurrentPage() {
    document.getElementById('crumbTitle').textContent = PAGE_TITLES[state.page] || state.page;
    document.querySelectorAll('#mainNav .nav-item').forEach(el => {
      el.classList.toggle('active', el.dataset.page === state.page);
    });
    const box = document.getElementById('pageContainer');
    if (state.page === 'accounts') await renderAccountsPage(box);
    else if (state.page === 'mail') await renderMailPage(box);
    else if (state.page === 'activities') await renderActivitiesPage(box);
    else if (state.page === 'settings') await window.renderSettingsModule(box, gm);
    else if (state.page === 'audit_clear') await renderFastClearPage(box);
    else if (state.page === 'cdk') await renderCdkPage(box);
    else if (state.page === 'oplog') await renderOpLogPage(box);
  }

  // =========================================================================
  // 模块 1：账号管理（1:1 复刻截图 #1 同屏工作台）
  // =========================================================================
  async function renderAccountsPage(box) {
    const ws = await api('/api/admin/gm-accounts-workspace');
    if (ws?.ok) state.workspace = ws;
    const stats = state.workspace?.stats || { todayRegistrations: 0, onlineAccounts: 0, totalAccounts: 0, totalCharacters: 0 };
    const allAccts = state.workspace?.accounts || [];
    const allChars = state.workspace?.characters || [];

    // 过滤账号
    const aq = state.acctQuery.trim().toLowerCase();
    const accts = allAccts.filter(a => {
      if (state.sameIpOnly && (a.sameIpCount || 0) < 2) return false;
      if (aq && !a.account.toLowerCase().includes(aq) && !(a.lastIp || '').includes(aq)) return false;
      return true;
    });

    // 过滤角色
    const cq = state.charQuery.trim().toLowerCase();
    const chars = allChars.filter(c => {
      if (state.filterByAccount && c.account.toLowerCase() !== state.filterByAccount.toLowerCase()) return false;
      if (state.charViewMode === 'online' && !c.online) return false;
      if (cq && !c.name.toLowerCase().includes(cq) && !c.account.toLowerCase().includes(cq) && String(c.id) !== cq) return false;
      return true;
    });

    box.innerHTML = `
      <div class="page-head">
        <div>
          <h2>账号管理</h2>
          <div class="sub">查询玩家、调整角色、配置物品与发邮件，在同一屏完成。</div>
        </div>
      </div>

      <div class="search-stats-bar">
        <div class="form-row" style="flex:1;max-width:520px;">
          <input id="inpAcctSearch" type="text" placeholder="🔍 输入账号或 IP 模糊查询" value="${esc(state.acctQuery)}" style="max-width:220px;" />
          <div class="stats-inline">
            <span>今日注册<strong>${stats.todayRegistrations}</strong></span>
            <span>在线账号<strong style="color:#4ade80">${stats.onlineAccounts}</strong></span>
            <span>账号<strong>${stats.totalAccounts}</strong></span>
            <span>角色<strong>${stats.totalCharacters}</strong></span>
          </div>
        </div>
        <div class="form-row">
          <input id="inpCharSearch" type="text" placeholder="🔍 输入角色名 / ID" value="${esc(state.charQuery)}" style="width:190px;" />
          <button class="btn btn-sm" id="btnDoSearch">查询</button>
        </div>
      </div>

      <div class="grid-2">
        <!-- 左侧账号列表 -->
        <div class="card">
          <div class="card-head">
            <div class="card-title">账号列表 <span class="card-hint">双击筛选角色 · 点击操作管理账号</span></div>
            <div class="form-row">
              <button class="btn btn-sm ${state.sameIpOnly ? 'btn-active' : ''}" id="btnSameIp">相同 IP 账号</button>
              <button class="btn btn-sm btn-primary" id="btnAddAcct">+ 注册账号</button>
            </div>
          </div>
          <div class="table-wrap" style="height:228px;">
            <table>
              <thead><tr><th>#</th><th>账号</th><th>会话</th><th>点券</th><th>代币券</th><th>角色</th><th>最近登录 IP</th><th>操作</th></tr></thead>
              <tbody>
                ${accts.length === 0 ? `<tr><td colspan="8" style="text-align:center;color:var(--text-dim);padding:24px;">暂无账号记录</td></tr>` :
                  accts.slice(0, 100).map((a, idx) => `
                    <tr class="${state.filterByAccount === a.account ? 'row-selected' : ''}" data-acct-dbl="${esc(a.account)}">
                      <td>${idx + 1}</td>
                      <td>
                        <strong>${esc(a.account)}</strong>
                        ${a.hasPrivilege ? '<span class="badge badge-warn" style="margin-left:3px;">特权</span>' : ''}
                        ${a.banned || a.disabled ? '<span class="badge badge-danger" style="margin-left:3px;">封禁</span>' : ''}
                      </td>
                      <td><span class="badge ${a.online ? 'badge-online' : 'badge-offline'}">${a.online ? '在线' : '离线'}</span></td>
                      <td>${Number(a.cera).toLocaleString()}</td>
                      <td>${Number(a.tokenCera).toLocaleString()}</td>
                      <td>${a.characters}</td>
                      <td style="font-family:Consolas,monospace;font-size:11px;">${esc(a.lastIp || '-')}</td>
                      <td><button class="btn btn-sm" data-acct-op="${esc(a.account)}">···</button></td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
        </div>

        <!-- 右侧角色列表 -->
        <div class="card">
          <div class="card-head">
            <div class="card-title">角色列表 <span class="card-hint">${state.filterByAccount ? `已筛选账号: ${esc(state.filterByAccount)}` : (state.charViewMode === 'online' ? '当前在线角色' : '全部角色')}</span></div>
            <div class="form-row">
              ${state.filterByAccount ? `<button class="btn btn-sm" id="btnClearAcctFilter">清除筛选</button>` : ''}
              <button class="btn btn-sm ${state.charViewMode === 'all' ? 'btn-active' : ''}" id="btnCharAll">查看所有</button>
              <button class="btn btn-sm ${state.charViewMode === 'online' ? 'btn-active' : ''}" id="btnCharOn">在线角色</button>
            </div>
          </div>
          <div class="table-wrap" style="height:228px;">
            <table>
              <thead><tr><th style="width:28px;"><input type="checkbox" id="chkAllChars" /></th><th>账号</th><th>角色名</th><th>职业</th><th>等级</th><th>状态</th><th>操作</th></tr></thead>
              <tbody>
                ${chars.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-dim);padding:24px;">暂无匹配角色</td></tr>` :
                  chars.slice(0, 120).map(c => {
                    const key = `${c.account}/${c.name}`;
                    const checked = state.selectedChars.has(key);
                    return `
                      <tr class="${checked ? 'row-selected' : ''}">
                        <td><input type="checkbox" data-char-chk="${esc(key)}" data-acct="${esc(c.account)}" data-cname="${esc(c.name)}" ${checked ? 'checked' : ''} /></td>
                        <td>${esc(c.account)}</td>
                        <td><strong>${esc(c.name)}</strong></td>
                        <td>${esc(JOB_NAMES[c.job] || '职业' + c.job)}</td>
                        <td>${c.level}</td>
                        <td><span class="badge ${c.online ? 'badge-online' : 'badge-offline'}">${c.online ? '在线' : '离线'}</span></td>
                        <td><button class="btn btn-sm" data-char-op="${esc(c.account)}|${esc(c.name)}|${c.level}">···</button></td>
                      </tr>
                    `;
                  }).join('')}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      <!-- 底部三栏同屏发件工作区：物品检索 + 物品参数 + 邮件附件 0/20 -->
      <div class="grid-3-mail">
        <!-- 物品检索 -->
        <div class="card" style="display:flex;flex-direction:column;">
          <div class="card-head">
            <div class="card-title">物品检索 <span class="card-hint">自动读取服务端 PVF</span></div>
          </div>
          <div class="form-row" style="margin-bottom:6px;">
            <input id="inpItemQ" type="text" placeholder="名称 / 物品 ID（如 异界徽章 / 龙袍）" value="${esc(state.itemQuery)}" />
            <button class="btn btn-sm btn-primary" id="btnItemSearch">搜索</button>
          </div>
          <div class="form-row" style="margin-bottom:8px;">
            ${[['', '全部'], ['equipment', '装备'], ['stackable', '道具']].map(([k, lbl]) => `
              <button class="btn btn-sm ${state.itemKind === k ? 'btn-active' : ''}" data-ikind="${k}">${lbl}</button>
            `).join('')}
          </div>
          <div id="itemSearchList" style="flex:1;min-height:195px;max-height:225px;overflow-y:auto;border:1px solid var(--border);border-radius:6px;background:rgba(0,0,0,0.12);">
            ${renderItemSearchRows()}
          </div>
        </div>

        <!-- 物品参数 -->
        <div class="card">
          <div class="card-head"><div class="card-title">物品参数</div></div>
          <div id="pickedItemHeader" style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:6px;background:var(--bg-input);border:1px solid var(--border);margin-bottom:8px;min-height:38px;">
            ${state.pickedItem ? `<img class="item-icon" src="/api/admin/catalog/icon/${state.pickedItem.id}" onerror="this.style.visibility='hidden'" /><div><div style="font-weight:600;font-size:12px;">${esc(state.pickedItem.name)}</div><div class="item-id">ID ${state.pickedItem.id}</div></div>` : `<span style="color:#fbbf24;font-size:12px;">⚔ 请选择左侧物品或手填 ID</span>`}
          </div>
          <div class="grid-eq-2">
            <div class="field"><label class="field-label">物品 ID</label><input id="pItemId" type="number" value="${state.pickedItem?.id || ''}" /></div>
            <div class="field"><label class="field-label">数量</label><input id="pItemQty" type="number" min="1" max="99999" value="1" /></div>
            <div class="field"><label class="field-label">强化 (0-31)</label><input id="pItemUp" type="number" min="0" max="31" value="0" /></div>
            <div class="field"><label class="field-label">锻造 (0-8)</label><input id="pItemRef" type="number" min="0" max="99" value="0" /></div>
            <div class="field"><label class="field-label">增幅数值</label><input id="pItemAmpVal" type="number" min="0" value="0" /></div>
            <div class="field"><label class="field-label">增幅属性</label>
              <select id="pItemAmpType"><option value="0">无</option><option value="1">体力</option><option value="2">精神</option><option value="3">力量</option><option value="4">智力</option></select>
            </div>
            <div class="field"><label class="field-label">装备品级</label>
              <select id="pItemQual"><option value="">默认</option><option value="100">最上级 (100)</option><option value="90">上级 (90)</option><option value="80">中级 (80)</option></select>
            </div>
            <div class="field"><label class="field-label">绑定/期限</label>
              <select id="pItemBind"><option value="default">按物品规则</option><option value="unseal">立即解封</option><option value="forever">去除期限</option></select>
            </div>
          </div>
          <button class="btn btn-primary" id="btnAddToBasket" style="width:100%;">加入右侧附件 →</button>
        </div>

        <!-- 邮件附件 0/20 -->
        <div class="card" style="display:flex;flex-direction:column;">
          <div class="card-head">
            <div class="card-title">邮件附件 <span style="color:#60a5fa">${state.mailBasket.length} / 20</span></div>
            <div class="form-row">
              <span class="badge badge-blue">已选 ${state.selectedChars.size} 个角色</span>
              <button class="btn btn-sm" id="btnClearBasket">🗑 清空</button>
            </div>
          </div>
          <div class="table-wrap" style="height:132px;margin-bottom:8px;">
            <table>
              <thead><tr><th>物品</th><th>数量</th><th>强/锻/增</th><th>品级</th><th>操作</th></tr></thead>
              <tbody>
                ${state.mailBasket.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:32px;">请从左侧添加附件，或仅发金币</td></tr>` :
                  state.mailBasket.map((b, i) => `
                    <tr>
                      <td><strong>${esc(b.name || '#' + b.itemId)}</strong> <span class="item-id">${b.itemId}</span></td>
                      <td>${b.count}</td>
                      <td>+${b.upgrade} / 锻${b.refine}${b.amp ? ' / ' + b.amp : ''}</td>
                      <td>${b.quality || '默认'}</td>
                      <td><button class="btn btn-sm btn-danger" data-rm-basket="${i}">✕</button></td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
          <div class="grid-eq-2" style="gap:8px;">
            <div class="field" style="margin-bottom:6px;"><label class="field-label">标题</label><input id="inpMailTitle" type="text" value="${esc(state.mailTitle)}" /></div>
            <div class="field" style="margin-bottom:6px;"><label class="field-label">金币</label><input id="inpMailGold" type="number" min="0" value="${state.mailGold}" /></div>
          </div>
          <div class="field" style="margin-bottom:8px;"><label class="field-label">内容</label><input id="inpMailBody" type="text" value="${esc(state.mailBody)}" /></div>
          <div class="form-row" style="justify-content:space-between;">
            <div class="form-row">
              <button class="btn btn-sm" id="btnLoadTpl">📂 载入</button>
              <button class="btn btn-sm" id="btnSaveTpl">💾 保存</button>
            </div>
            <div class="form-row">
              <button class="btn btn-sm" id="btnSendOnline">发在线玩家</button>
              <button class="btn btn-sm btn-primary" id="btnSendSelected">✈ 发送选中角色邮件</button>
            </div>
          </div>
        </div>
      </div>

      <!-- 底部操作记录 -->
      <div class="card">
        <div class="card-head" style="margin-bottom:6px;">
          <div class="card-title">操作记录 <span class="card-hint">显示本次会话的结果与失败原因</span></div>
          <button class="btn btn-sm" id="btnCopyLog">复制</button>
        </div>
        <div class="op-log-box" id="sessionOpLog">${esc(state.sessionLogs.join('\n') || '尚无操作记录。')}</div>
      </div>
    `;

    // 绑定事件
    const bindSearch = () => {
      state.acctQuery = document.getElementById('inpAcctSearch').value;
      state.charQuery = document.getElementById('inpCharSearch').value;
      renderAccountsPage(box);
    };
    document.getElementById('btnDoSearch').onclick = bindSearch;
    document.getElementById('inpAcctSearch').onkeydown = e => { if (e.key === 'Enter') bindSearch(); };
    document.getElementById('inpCharSearch').onkeydown = e => { if (e.key === 'Enter') bindSearch(); };
    document.getElementById('btnSameIp').onclick = () => { state.sameIpOnly = !state.sameIpOnly; renderAccountsPage(box); };
    document.getElementById('btnCharAll').onclick = () => { state.charViewMode = 'all'; renderAccountsPage(box); };
    document.getElementById('btnCharOn').onclick = () => { state.charViewMode = 'online'; renderAccountsPage(box); };
    if (document.getElementById('btnClearAcctFilter'))
      document.getElementById('btnClearAcctFilter').onclick = () => { state.filterByAccount = null; renderAccountsPage(box); };

    box.querySelectorAll('[data-acct-dbl]').forEach(tr => {
      tr.ondblclick = () => { state.filterByAccount = tr.dataset.acctDbl; state.charViewMode = 'all'; renderAccountsPage(box); };
    });

    box.querySelectorAll('[data-char-chk]').forEach(chk => {
      chk.onchange = () => {
        const key = chk.dataset.charChk;
        if (chk.checked) state.selectedChars.set(key, { account: chk.dataset.acct, name: chk.dataset.cname });
        else state.selectedChars.delete(key);
        renderAccountsPage(box);
      };
    });
    document.getElementById('chkAllChars').onchange = e => {
      chars.slice(0, 120).forEach(c => {
        const key = `${c.account}/${c.name}`;
        if (e.target.checked) state.selectedChars.set(key, { account: c.account, name: c.name });
        else state.selectedChars.delete(key);
      });
      renderAccountsPage(box);
    };

    // 注册账号弹窗
    document.getElementById('btnAddAcct').onclick = () => {
      openModal('GM 注册新游戏账号', `
        <div class="field"><label class="field-label">账号（3-30位字母/数字/下划线）</label><input id="mRegAcc" type="text" /></div>
        <div class="field"><label class="field-label">密码（至少 6 位）</label><input id="mRegPwd" type="password" /></div>
      `, async () => {
        const account = document.getElementById('mRegAcc').value.trim();
        const password = document.getElementById('mRegPwd').value;
        const r = await api('/api/admin/gm/accounts/register', { method: 'POST', body: JSON.stringify({ account, password, revision: 0, confirm: true }) });
        if (r?.ok) { closeModal(); toast(`账号 ${account} 注册成功`, true); logOp(`注册账号 ${account} -> OK`); renderAccountsPage(box); }
        else toast(r?.error || '注册失败', false);
      });
    };

    // 账号快捷管理弹窗
    box.querySelectorAll('[data-acct-op]').forEach(btn => {
      btn.onclick = () => {
        const acct = btn.dataset.acctOp;
        const row = allAccts.find(x => x.account === acct);
        openModal(`管理账号：${acct}`, `
          <div class="grid-eq-2" style="margin-bottom:10px;">
            <div class="field"><label class="field-label">点券/代币券币种</label>
              <select id="mCurKey"><option value="cera">点券 (cera)</option><option value="token-cera">代币券 (token-cera)</option></select>
            </div>
            <div class="field"><label class="field-label">增减方式</label>
              <select id="mCurOp"><option value="add">增加 (add)</option><option value="sub">扣除 (sub)</option><option value="set">设为 (set)</option></select>
            </div>
          </div>
          <div class="form-row" style="margin-bottom:12px;">
            <input id="mCurAmt" type="number" value="10000" placeholder="数量" />
            <button class="btn btn-primary" id="mBtnCur">执行货币调整</button>
          </div>
          <hr style="border:0;border-top:1px solid var(--border);margin:10px 0;" />
          <div class="form-row" style="margin-bottom:10px;">
            <input id="mNewPwd" type="password" placeholder="重置登录新密码（至少6位）" />
            <button class="btn" id="mBtnPwd">重置密码</button>
          </div>
          <div class="form-row" style="flex-wrap:wrap;">
            <button class="btn btn-success btn-sm" id="mBtnPriv30">开通 30 天特权卡</button>
            <button class="btn btn-sm" id="mBtnKick">踢下线</button>
            <button class="btn btn-danger btn-sm" id="mBtnBan">封禁账号</button>
          </div>
        `, null);
        document.getElementById('mBtnCur').onclick = async () => {
          const key = document.getElementById('mCurKey').value, op = document.getElementById('mCurOp').value, amount = Number(document.getElementById('mCurAmt').value);
          const r = await api('/api/admin/gm/account-currency', { method: 'POST', body: JSON.stringify({ account: acct, key, op, amount, confirm: true }) });
          toast(r?.ok ? '货币调整成功' : (r?.error || '失败（需至少有1个角色）'), !!r?.ok);
          logOp(`账号 ${acct} ${key} ${op} ${amount} -> ${r?.ok ? 'OK' : r?.error}`);
          if (r?.ok) { closeModal(); renderAccountsPage(box); }
        };
        document.getElementById('mBtnPwd').onclick = async () => {
          const password = document.getElementById('mNewPwd').value;
          const r = await api('/api/admin/gm/accounts/password', { method: 'POST', body: JSON.stringify({ account: acct, password, revision: row?.revision || 0, confirm: true }) });
          toast(r?.ok ? '密码已重置' : (r?.error || '失败'), !!r?.ok);
          if (r?.ok) closeModal();
        };
        document.getElementById('mBtnPriv30').onclick = async () => {
          const r = await api('/api/admin/privilege/grant', { method: 'POST', body: JSON.stringify({ account: acct, days: 30, note: 'GM账号面板开通' }) });
          toast(r?.ok ? `已为 ${acct} 开通 30 天特权卡` : '失败', !!r?.ok);
          if (r?.ok) { closeModal(); renderAccountsPage(box); }
        };
        document.getElementById('mBtnKick').onclick = async () => {
          const r = await api('/api/admin/gm/disconnect', { method: 'POST', body: JSON.stringify({ account: acct, confirm: true }) });
          toast(r?.ok ? '已断开连接' : (r?.error || '账号不在线'), !!r?.ok);
        };
        document.getElementById('mBtnBan').onclick = async () => {
          const reason = prompt('输入封禁原因：', '违规操作');
          if (reason === null) return;
          const r = await api('/api/admin/bans', { method: 'POST', body: JSON.stringify({ targetType: 'account', targetValue: acct, reason, durationHours: null }) });
          toast(r?.ok ? `已封禁 ${acct}` : '封禁失败', !!r?.ok);
          if (r?.ok) { closeModal(); renderAccountsPage(box); }
        };
      };
    });

    // 角色快捷操作弹窗
    box.querySelectorAll('[data-char-op]').forEach(btn => {
      btn.onclick = () => {
        const [acct, cname, lvl] = btn.dataset.charOp.split('|');
        openModal(`调整角色：${cname} (${acct})`, `
          <div class="grid-eq-2">
            <div class="field"><label class="field-label">调整等级 (1-95)</label>
              <div class="form-row"><input id="mChLvl" type="number" min="1" max="95" value="${lvl}" /><button class="btn btn-primary btn-sm" id="mBtnLvl">修改</button></div>
            </div>
            <div class="field"><label class="field-label">开通黑钻天数 (0清空)</label>
              <div class="form-row"><input id="mChBd" type="number" min="0" max="3650" value="30" /><button class="btn btn-primary btn-sm" id="mBtnBd">设置</button></div>
            </div>
            <div class="field"><label class="field-label">背包金币设为</label>
              <div class="form-row"><input id="mChGold" type="number" min="0" value="10000000" /><button class="btn btn-sm" id="mBtnGold">修改</button></div>
            </div>
            <div class="field"><label class="field-label">转职觉醒 (分支1-5 / 觉醒0-2)</label>
              <div class="form-row"><input id="mChBr" type="number" value="1" style="width:60px;" /><input id="mChAw" type="number" value="2" style="width:60px;" /><button class="btn btn-sm" id="mBtnJob">转职</button></div>
            </div>
          </div>
          <div class="form-row" style="margin-top:10px;flex-wrap:wrap;">
            <button class="btn btn-sm" id="mBtnRet">强制回选角</button>
            <button class="btn btn-sm" id="mBtnEquipSlot">解锁辅助/魔法石/耳环</button>
            <button class="btn btn-sm" id="mBtnFatFill">填满疲劳蓄电池</button>
          </div>
        `, null);
        const call = async (path, body, msg) => {
          const r = await api('/api/admin/gm/' + path, { method: 'POST', body: JSON.stringify(Object.assign({ account: acct, name: cname, confirm: true }, body)) });
          toast(r?.ok ? msg : (r?.error || '操作失败'), !!r?.ok);
          logOp(`${acct}/${cname} ${path} -> ${r?.ok ? 'OK' : r?.error}`);
          if (r?.ok) renderAccountsPage(box);
        };
        document.getElementById('mBtnLvl').onclick = () => call('level', { level: Number(document.getElementById('mChLvl').value) }, '等级已更新');
        document.getElementById('mBtnBd').onclick = () => call('black-diamond', { days: Number(document.getElementById('mChBd').value) }, '黑钻天数已更新');
        document.getElementById('mBtnGold').onclick = () => call('gold', { gold: Number(document.getElementById('mChGold').value) }, '金币已更新');
        document.getElementById('mBtnJob').onclick = () => call('job', { branch: Number(document.getElementById('mChBr').value), awakening: Number(document.getElementById('mChAw').value) }, '转职成功');
        document.getElementById('mBtnRet').onclick = () => call('kick', {}, '已强制回选角');
        document.getElementById('mBtnEquipSlot').onclick = () => call('equip-slots', { flags: 19, returnFirst: true }, '已解锁三槽');
        document.getElementById('mBtnFatFill').onclick = () => call('fatigue-battery-fill', {}, '已填满疲劳蓄电池');
      };
    });

    // 物品搜索
    const doItemSearch = async () => {
      state.itemQuery = document.getElementById('inpItemQ').value.trim();
      const res = await api(`/api/admin/catalog/search?pageSize=50&q=${encodeURIComponent(state.itemQuery)}&kind=${encodeURIComponent(state.itemKind)}`);
      state.itemResults = res?.items || [];
      const list = document.getElementById('itemSearchList');
      list.innerHTML = renderItemSearchRows();
      bindItemRowClicks();
    };
    const bindItemRowClicks = () => {
      box.querySelectorAll('[data-item-idx]').forEach(el => {
        el.onclick = () => {
          state.pickedItem = state.itemResults[Number(el.dataset.itemIdx)];
          document.getElementById('pItemId').value = state.pickedItem.id;
          document.getElementById('pickedItemHeader').innerHTML = `<img class="item-icon" src="/api/admin/catalog/icon/${state.pickedItem.id}" onerror="this.style.visibility='hidden'" /><div><div style="font-weight:600;font-size:12px;">${esc(state.pickedItem.name)}</div><div class="item-id">ID ${state.pickedItem.id}</div></div>`;
        };
      });
    };
    bindItemRowClicks();
    document.getElementById('btnItemSearch').onclick = doItemSearch;
    document.getElementById('inpItemQ').onkeydown = e => { if (e.key === 'Enter') doItemSearch(); };
    box.querySelectorAll('[data-ikind]').forEach(b => {
      b.onclick = () => { state.itemKind = b.dataset.ikind; doItemSearch(); renderAccountsPage(box); };
    });

    // 加入邮件附件篮 (0..20)
    document.getElementById('btnAddToBasket').onclick = () => {
      if (state.mailBasket.length >= 20) return toast('最多添加 20 件附件', false);
      const itemId = Number(document.getElementById('pItemId').value);
      if (!itemId || itemId <= 0) return toast('请先选择物品或填写有效物品 ID', false);
      const count = Math.max(1, Number(document.getElementById('pItemQty').value) || 1);
      const upgrade = Math.max(0, Number(document.getElementById('pItemUp').value) || 0);
      const refine = Math.max(0, Number(document.getElementById('pItemRef').value) || 0);
      const ampType = Number(document.getElementById('pItemAmpType').value) || 0;
      const ampVal = Number(document.getElementById('pItemAmpVal').value) || 0;
      const amp = (ampType > 0 && ampVal > 0) ? `amp:${ampType}:${ampVal}` : null;
      const qualStr = document.getElementById('pItemQual').value;
      const bindMode = document.getElementById('pItemBind').value;
      state.mailBasket.push({
        itemId, count, upgrade, refine, amp,
        quality: qualStr ? Number(qualStr) : null,
        unseal: bindMode === 'unseal' ? true : null,
        clearPeriod: bindMode === 'forever' ? true : null,
        name: state.pickedItem?.id === itemId ? state.pickedItem.name : `物品 #${itemId}`
      });
      renderAccountsPage(box);
    };

    box.querySelectorAll('[data-rm-basket]').forEach(b => {
      b.onclick = () => { state.mailBasket.splice(Number(b.dataset.rmBasket), 1); renderAccountsPage(box); };
    });
    document.getElementById('btnClearBasket').onclick = () => { state.mailBasket = []; renderAccountsPage(box); };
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
      logOp(`发邮件(${onlineOnly ? '全部在线' : targets.length + '人'}): ${r?.message || r?.error}`);
    };
    document.getElementById('btnSendSelected').onclick = () => sendBatchMail(false);
    document.getElementById('btnSendOnline').onclick = () => sendBatchMail(true);

    document.getElementById('btnSaveTpl').onclick = async () => {
      const name = prompt('输入邮件模板名称：', state.mailTitle || '常用礼包');
      if (!name) return;
      const r = await api('/api/admin/mail-templates', {
        method: 'POST',
        body: JSON.stringify({ name, title: state.mailTitle, body: state.mailBody, gold: state.mailGold, items: state.mailBasket })
      });
      toast(r?.ok ? `已保存邮件模板「${name}」` : '保存失败', !!r?.ok);
    };
    document.getElementById('btnLoadTpl').onclick = async () => {
      const r = await api('/api/admin/mail-templates');
      const list = r?.templates || [];
      openModal('载入邮件模板', list.length === 0 ? '<div style="color:var(--text-dim)">尚无已保存的模板</div>' : list.map((t, i) => `
        <div class="activity-card" data-load-tpl="${i}">
          <strong>${esc(t.name)}</strong> <span class="card-hint">金币 ${t.gold} · ${JSON.parse(t.itemsJson || '[]').length} 附件</span>
          <div style="font-size:12px;color:var(--text-muted);margin-top:3px;">${esc(t.title)} — ${esc(t.body)}</div>
        </div>
      `).join(''), null);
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
      toast('已复制操作记录', true);
    };
  }

  function renderItemSearchRows() {
    if (!state.itemResults.length) return `<div style="padding:20px;text-align:center;color:var(--text-dim);">输入名称或 ID，点击搜索读取服务端 PVF 物品。</div>`;
    return state.itemResults.map((it, idx) => `
      <div class="item-row ${state.pickedItem?.id === it.id ? 'active' : ''}" data-item-idx="${idx}">
        <img class="item-icon" src="/api/admin/catalog/icon/${it.id}" onerror="this.style.visibility='hidden'" />
        <div class="item-name" title="${esc(it.name)}">${esc(it.name)}</div>
        <div class="item-id">${it.id}</div>
      </div>
    `).join('');
  }

  // =========================================================================
  // 模块 2：邮件管理
  // =========================================================================
  async function renderMailPage(box) {
    const [histRes, tplRes] = await Promise.all([api('/api/admin/mail-history?limit=150'), api('/api/admin/mail-templates')]);
    const hist = histRes?.rows || [];
    const tpls = tplRes?.templates || [];
    box.innerHTML = `
      <div class="page-head">
        <div><h2>邮件管理</h2><div class="sub">查看 GM 发件历史记录与可复用邮件模板库</div></div>
        <button class="btn btn-primary" id="btnGoMailSend">前往账号管理发件</button>
      </div>
      <div class="card">
        <div class="card-head"><div class="card-title">邮件模板库 (${tpls.length})</div></div>
        <div class="table-wrap" style="max-height:190px;">
          <table>
            <thead><tr><th>模板名称</th><th>邮件标题</th><th>金币</th><th>附件数</th><th>操作</th></tr></thead>
            <tbody>
              ${tpls.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:16px;">暂无邮件模板（可在账号管理页编辑后点击「保存」）</td></tr>` :
                tpls.map((t, i) => `
                  <tr>
                    <td><strong>${esc(t.name)}</strong></td>
                    <td>${esc(t.title)}</td>
                    <td>${Number(t.gold).toLocaleString()}</td>
                    <td>${JSON.parse(t.itemsJson || '[]').length} 项</td>
                    <td>
                      <button class="btn btn-sm btn-primary" data-use-tpl="${i}">载入发件</button>
                      <button class="btn btn-sm btn-danger" data-del-tpl="${t.id}">删除</button>
                    </td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
      <div class="card">
        <div class="card-head"><div class="card-title">GM 发件历史记录 (${hist.length})</div></div>
        <div class="table-wrap" style="max-height:360px;">
          <table>
            <thead><tr><th>时间</th><th>操作人</th><th>收件目标</th><th>标题</th><th>金币</th><th>附件数</th><th>结果</th></tr></thead>
            <tbody>
              ${hist.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-dim);padding:20px;">暂无发件记录</td></tr>` :
                hist.map(h => `
                  <tr>
                    <td style="white-space:nowrap;">${fmtTime(h.createdAt)}</td>
                    <td>${esc(h.operator)}</td>
                    <td><strong>${esc(h.targetDesc)}</strong></td>
                    <td>${esc(h.title)}</td>
                    <td>${Number(h.gold).toLocaleString()}</td>
                    <td>${JSON.parse(h.itemsJson || '[]').length}</td>
                    <td><span class="badge ${h.status.startsWith('OK') ? 'badge-online' : 'badge-danger'}">${esc(h.status)}</span></td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnGoMailSend').onclick = () => { state.page = 'accounts'; renderCurrentPage(); };
    box.querySelectorAll('[data-use-tpl]').forEach(b => {
      b.onclick = () => {
        const t = tpls[Number(b.dataset.useTpl)];
        state.mailTitle = t.title; state.mailBody = t.body; state.mailGold = t.gold;
        try { state.mailBasket = JSON.parse(t.itemsJson || '[]'); } catch { state.mailBasket = []; }
        state.page = 'accounts';
        renderCurrentPage();
        toast(`已载入模板「${t.name}」`, true);
      };
    });
    box.querySelectorAll('[data-del-tpl]').forEach(b => {
      b.onclick = async () => { await api('/api/admin/mail-templates/' + b.dataset.delTpl, { method: 'DELETE' }); renderMailPage(box); };
    });
  }

  // =========================================================================
  // 模块 3：活动排期（1:1 复刻截图 #2）
  // =========================================================================
  async function renderActivitiesPage(box) {
    const res = await api('/api/admin/activities');
    const schedules = res?.schedules || [];
    const runs = res?.runs || [];
    const ed = state.editingActivity || {
      id: null, name: '每日在线邮件', activityType: 'daily_online_mail', mode: 'range',
      startAt: Math.floor(Date.now() / 1000), endAt: Math.floor(Date.now() / 1000) + 7 * 86400,
      weekdays: [0,1,2,3,4,5,6], dailyTime: '20:00', eligibility: 'per_char_daily_online',
      mailTitle: '每日在线奖励', mailBody: '感谢您的支持，祝您游戏愉快！',
      gold: 0, items: [], params: { hellEquipmentCountPercent: 200, intervalMinutes: 15, cera: 100, tokenCera: 0 }, enabled: true
    };
    state.editingActivity = ed;

    const toLocalDt = sec => {
      const d = new Date((sec || Math.floor(Date.now() / 1000)) * 1000);
      const p = n => String(n).padStart(2, '0');
      return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
    };

    box.innerHTML = `
      <div class="page-head">
        <div><h2>活动排期</h2><div class="sub">安排限时活动与每日奖励，查看每一批执行结果（时间统一使用北京时间 UTC+08:00）</div></div>
      </div>
      <div class="tab-strip">
        <button class="tab-btn ${state.actTab === 'schedules' ? 'active' : ''}" data-atab="schedules">活动排期</button>
        <button class="tab-btn ${state.actTab === 'runs' ? 'active' : ''}" data-atab="runs">执行记录 (${runs.length})</button>
        <button class="tab-btn ${state.actTab === 'overview' ? 'active' : ''}" data-atab="overview">当前活动与福利</button>
      </div>
      <div id="actBody"></div>
    `;
    box.querySelectorAll('[data-atab]').forEach(b => { b.onclick = () => { state.actTab = b.dataset.atab; renderActivitiesPage(box); }; });

    const body = document.getElementById('actBody');
    if (state.actTab === 'runs') {
      body.innerHTML = `
        <div class="card">
          <div class="card-title" style="margin-bottom:10px;">服务端排期执行记录</div>
          <div class="table-wrap" style="max-height:480px;">
            <table>
              <thead><tr><th>执行时间</th><th>活动名称</th><th>类型</th><th>结果详情</th><th>状态</th></tr></thead>
              <tbody>
                ${runs.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:24px;">暂无执行记录</td></tr>` :
                  runs.map(r => `
                    <tr>
                      <td style="white-space:nowrap;">${fmtTime(r.createdAt)}</td>
                      <td><strong>${esc(r.scheduleName)}</strong></td>
                      <td>${esc(r.activityType)}</td>
                      <td>${esc(r.summary)}</td>
                      <td><span class="badge ${r.ok ? 'badge-online' : 'badge-danger'}">${r.ok ? '成功' : '失败'}</span></td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
        </div>
      `;
      return;
    }

    if (state.actTab === 'overview') {
      const ov = await api('/api/admin/gm/configurations/ops-rules');
      const s = ov?.data?.configuration?.serverSettings;
      body.innerHTML = `
        <div class="card">
          <div class="card-title" style="margin-bottom:10px;">当前生效的核心福利状态</div>
          <div class="grid-eq-3">
            <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">深渊装备数量倍率</div><div style="font-size:18px;font-weight:700;color:#60a5fa;margin-top:4px;">${s?.hellEquipmentCountPercent ?? 100}%</div></div>
            <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">疲劳上限（普通/黑钻）</div><div style="font-size:18px;font-weight:700;color:#4ade80;margin-top:4px;">${s?.normalFatigueLimit ?? 156} / ${s?.blackDiamondFatigueLimit ?? 188}</div></div>
            <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">进行中排期活动</div><div style="font-size:18px;font-weight:700;color:#fbbf24;margin-top:4px;">${schedules.filter(x => x.enabled).length} 项</div></div>
          </div>
        </div>
      `;
      return;
    }

    // 主视图：左编辑器 + 右排期卡片（完全对齐截图 #2）
    body.innerHTML = `
      <div class="grid-2" style="grid-template-columns:1.35fr 0.85fr;">
        <div class="card">
          <div class="card-head">
            <div><div class="card-title">编辑活动</div><div class="card-hint">时间统一使用北京时间 UTC+08:00</div></div>
            <button class="btn btn-sm" id="btnActNew">+ 新建</button>
          </div>
          <div class="grid-eq-2">
            <div class="field"><label class="field-label">活动类型</label>
              <select id="aType">
                <option value="daily_online_mail" ${ed.activityType === 'daily_online_mail' ? 'selected' : ''}>每日在线邮件</option>
                <option value="hell_rate_weekly" ${ed.activityType === 'hell_rate_weekly' ? 'selected' : ''}>深渊装备数量倍率·每周</option>
                <option value="online_points" ${ed.activityType === 'online_points' ? 'selected' : ''}>在线泡点·长期</option>
                <option value="native_event" ${ed.activityType === 'native_event' ? 'selected' : ''}>原生活动·长期</option>
              </select>
            </div>
            <div class="field"><label class="field-label">生效方式</label>
              <select id="aMode">
                <option value="range" ${ed.mode === 'range' ? 'selected' : ''}>指定起止时间</option>
                <option value="weekly" ${ed.mode === 'weekly' ? 'selected' : ''}>每周指定星期</option>
                <option value="permanent" ${ed.mode === 'permanent' ? 'selected' : ''}>长期生效</option>
              </select>
            </div>
            <div class="field"><label class="field-label">活动名称</label><input id="aName" type="text" value="${esc(ed.name)}" /></div>
            <div class="field"><label class="field-label">每日发送时刻</label><input id="aTime" type="time" value="${esc(ed.dailyTime || '20:00')}" /></div>
            <div class="field"><label class="field-label">开始时间</label><input id="aStart" type="datetime-local" value="${toLocalDt(ed.startAt)}" /></div>
            <div class="field"><label class="field-label">结束时间</label><input id="aEnd" type="datetime-local" value="${toLocalDt(ed.endAt)}" /></div>
          </div>
          <div class="field">
            <label class="field-label">生效星期</label>
            <div class="form-row" style="flex-wrap:wrap;gap:12px;">
              ${[['1','周一'],['2','周二'],['3','周三'],['4','周四'],['5','周五'],['6','周六'],['0','周日']].map(([d, lbl]) => `
                <label style="display:flex;align-items:center;gap:4px;"><input type="checkbox" class="aWd" value="${d}" ${(ed.weekdays || []).includes(Number(d)) ? 'checked' : ''} /> ${lbl}</label>
              `).join('')}
            </div>
          </div>
          ${ed.activityType === 'hell_rate_weekly' ? `
            <div class="field"><label class="field-label">活动期间深渊装备数量倍率 (%)（到期自动恢复原倍率）</label><input id="aHellPct" type="number" value="${ed.params?.hellEquipmentCountPercent ?? 200}" /></div>
          ` : ''}
          ${ed.activityType === 'online_points' ? `
            <div class="grid-eq-3">
              <div class="field"><label class="field-label">泡点间隔(分钟)</label><input id="aPtsInt" type="number" value="${ed.params?.intervalMinutes ?? 15}" /></div>
              <div class="field"><label class="field-label">每次点券</label><input id="aPtsCera" type="number" value="${ed.params?.cera ?? 100}" /></div>
              <div class="field"><label class="field-label">每次代币券</label><input id="aPtsTok" type="number" value="${ed.params?.tokenCera ?? 0}" /></div>
            </div>
          ` : ''}
          <div class="grid-eq-2">
            <div class="field"><label class="field-label">邮件标题</label><input id="aMTitle" type="text" value="${esc(ed.mailTitle)}" /></div>
            <div class="field"><label class="field-label">随附金币</label><input id="aGold" type="number" value="${ed.gold || 0}" /></div>
          </div>
          <div class="field"><label class="field-label">邮件正文</label><textarea id="aMBody" rows="2">${esc(ed.mailBody)}</textarea></div>
          <div class="card" style="background:var(--bg-panel-alt);margin-bottom:10px;">
            <div class="card-head" style="margin-bottom:6px;">
              <div class="card-title">🎁 奖励附件 (${(ed.items || []).length} / 20)</div>
              <button class="btn btn-sm" id="btnActAddItem">+ 添加附件</button>
            </div>
            <div style="font-size:12px;color:var(--text-muted);">
              ${(ed.items || []).length === 0 ? '暂无物品附件，可仅发放金币/倍率/泡点。' :
                (ed.items || []).map((it, i) => `<span class="badge badge-blue" style="margin:2px;">${esc(it.name || '#' + it.itemId)} ×${it.count} <a href="#" data-act-rm="${i}" style="color:#f87171;">✕</a></span>`).join('')}
            </div>
          </div>
          <div class="info-banner" style="margin-bottom:10px;">邮件仅在时刻后的 5 分钟内建立批次，停机错过不补发。泡点和倍率活动到期会核对并恢复原设置。</div>
          <div class="form-row" style="justify-content:space-between;">
            <label style="display:flex;align-items:center;gap:6px;"><input type="checkbox" id="aEnabled" ${ed.enabled ? 'checked' : ''} /> 保存后启用</label>
            <div class="form-row">
              ${ed.id ? `<button class="btn btn-danger btn-sm" id="btnActDel">删除</button>` : ''}
              <button class="btn btn-primary" id="btnActSave">保存排期</button>
            </div>
          </div>
        </div>

        <!-- 右侧排期列表 -->
        <div style="display:flex;flex-direction:column;gap:10px;">
          <div class="card">
            <div class="card-head"><div class="card-title">活动排期 <span class="card-hint">${schedules.length} 个服务端活动</span></div></div>
            ${schedules.length === 0 ? `<div style="color:var(--text-dim);padding:16px;text-align:center;">暂无已配置的排期活动</div>` :
              schedules.map((s, i) => `
                <div class="activity-card ${ed.id === s.id ? 'active' : ''}" data-sel-act="${i}">
                  <div style="display:flex;justify-content:space-between;align-items:center;">
                    <strong>${esc(s.name)}</strong>
                    <span class="badge ${s.state === 'active' ? 'badge-online' : (s.enabled ? 'badge-blue' : 'badge-offline')}">${s.state === 'active' ? '进行中' : (s.enabled ? '待生效' : '已停用')}</span>
                  </div>
                  <div style="font-size:11.5px;color:var(--text-muted);margin-top:4px;">类型: ${esc(s.activityType)} · 每日 ${esc(s.dailyTime)}</div>
                  <div style="font-size:11px;color:var(--text-dim);margin-top:2px;">上次执行: ${s.lastRunAt ? fmtTime(s.lastRunAt) : '—'}</div>
                </div>
              `).join('')}
          </div>
        </div>
      </div>
    `;

    document.getElementById('aType').onchange = e => { ed.activityType = e.target.value; renderActivitiesPage(box); };
    document.getElementById('btnActNew').onclick = () => { state.editingActivity = null; renderActivitiesPage(box); };
    document.getElementById('btnActAddItem').onclick = () => {
      openItemPickerModal(item => {
        const cnt = Number(prompt(`输入【${item.name}】发放数量：`, '1')) || 1;
        ed.items = ed.items || [];
        ed.items.push({ itemId: item.id, count: cnt, name: item.name });
        renderActivitiesPage(box);
      });
    };
    body.querySelectorAll('[data-act-rm]').forEach(a => {
      a.onclick = e => { e.preventDefault(); ed.items.splice(Number(a.dataset.actRm), 1); renderActivitiesPage(box); };
    });
    body.querySelectorAll('[data-sel-act]').forEach(c => {
      c.onclick = () => {
        const s = schedules[Number(c.dataset.selAct)];
        state.editingActivity = {
          id: s.id, name: s.name, activityType: s.activityType, mode: s.mode,
          startAt: s.startAt, endAt: s.endAt,
          weekdays: JSON.parse(s.weekdaysJson || '[]'), dailyTime: s.dailyTime,
          eligibility: s.eligibility, mailTitle: s.mailTitle, mailBody: s.mailBody,
          gold: s.gold, items: JSON.parse(s.itemsJson || '[]'),
          params: JSON.parse(s.paramsJson || '{}'), enabled: s.enabled
        };
        renderActivitiesPage(box);
      };
    });
    if (document.getElementById('btnActDel')) {
      document.getElementById('btnActDel').onclick = async () => {
        if (!confirm('确认删除该活动排期？')) return;
        await api('/api/admin/activities/' + ed.id, { method: 'DELETE' });
        state.editingActivity = null;
        renderActivitiesPage(box);
      };
    }
    document.getElementById('btnActSave').onclick = async () => {
      const weekdays = Array.from(body.querySelectorAll('.aWd:checked')).map(x => Number(x.value));
      const params = Object.assign({}, ed.params || {});
      if (document.getElementById('aHellPct')) params.hellEquipmentCountPercent = Number(document.getElementById('aHellPct').value) || 200;
      if (document.getElementById('aPtsInt')) {
        params.intervalMinutes = Number(document.getElementById('aPtsInt').value) || 15;
        params.cera = Number(document.getElementById('aPtsCera').value) || 0;
        params.tokenCera = Number(document.getElementById('aPtsTok').value) || 0;
      }
      const payload = {
        id: ed.id,
        name: document.getElementById('aName').value.trim() || '定时活动',
        activityType: document.getElementById('aType').value,
        mode: document.getElementById('aMode').value,
        startAt: Math.floor(new Date(document.getElementById('aStart').value).getTime() / 1000) || 0,
        endAt: Math.floor(new Date(document.getElementById('aEnd').value).getTime() / 1000) || 0,
        weekdays,
        dailyTime: document.getElementById('aTime').value || '20:00',
        eligibility: 'per_char_daily_online',
        mailTitle: document.getElementById('aMTitle').value.trim(),
        mailBody: document.getElementById('aMBody').value.trim(),
        gold: Number(document.getElementById('aGold').value) || 0,
        items: ed.items || [],
        params,
        enabled: document.getElementById('aEnabled').checked
      };
      const r = await api('/api/admin/activities', { method: 'POST', body: JSON.stringify(payload) });
      if (r?.ok) { toast('活动排期已保存！', true); state.editingActivity = null; renderActivitiesPage(box); }
    };
  }

  // =========================================================================
  // 模块 5：副本核查
  // =========================================================================
  async function renderFastClearPage(box) {
    const r = await api('/api/admin/fast-clear-audit?limit=200');
    const lines = r?.lines || [];
    box.innerHTML = `
      <div class="page-head">
        <div><h2>副本核查</h2><div class="sub">监控异常极速通关（秒杀外挂/异常加速），配置自动审计或拒绝结算</div></div>
      </div>
      <div class="card">
        <div class="grid-eq-3">
          <div class="field"><label class="field-label">极速通关告警阈值 (毫秒，0=关闭)</label><input id="fcMs" type="number" min="0" max="600000" value="${r?.minClearMs ?? 5000}" /></div>
          <div class="field"><label class="field-label">触发动作</label>
            <select id="fcAct">
              <option value="Audit" ${r?.fastClearAction !== 'Reject' ? 'selected' : ''}>仅记录告警 (Audit)</option>
              <option value="Reject" ${r?.fastClearAction === 'Reject' ? 'selected' : ''}>直接拦截结算 (Reject)</option>
            </select>
          </div>
          <div class="field" style="display:flex;align-items:flex-end;"><button class="btn btn-primary" id="btnSaveFc">保存核查策略</button></div>
        </div>
      </div>
      <div class="card">
        <div class="card-head"><div class="card-title">异常通关实时日志 (${lines.length} 条)</div><button class="btn btn-sm" id="btnRefFc">↻ 刷新</button></div>
        <div class="log-viewer" style="height:360px;">${esc(lines.join('\n') || '暂无副本速通异常告警记录。')}</div>
      </div>
    `;
    document.getElementById('btnSaveFc').onclick = async () => {
      const res = await api('/api/admin/fast-clear-settings', {
        method: 'POST',
        body: JSON.stringify({ minClearMs: Number(document.getElementById('fcMs').value) || 0, fastClearAction: document.getElementById('fcAct').value })
      });
      toast(res?.message || '已保存', !!res?.ok);
    };
    document.getElementById('btnRefFc').onclick = () => renderFastClearPage(box);
  }

  // =========================================================================
  // 模块 6：CDK 与口令码（支持多附件 + 开通特权卡天数！）
  // =========================================================================
  async function renderCdkPage(box) {
    const res = await api('/api/admin/cdks');
    const camps = res?.campaigns || [];
    const reds = res?.redemptions || [];
    box.innerHTML = `
      <div class="page-head">
        <div><h2>CDK 与口令码</h2><div class="sub">生成单次批次 CDK 或全服共享口令码；支持自动开通/续期特权卡天数；玩家在游戏内输入 <code>/cdk 兑换码</code> 即可秒领</div></div>
      </div>
      <div class="grid-2" style="grid-template-columns:1fr 1.25fr;">
        <div class="card">
          <div class="card-title" style="margin-bottom:10px;">创建新 CDK / 口令码活动</div>
          <div class="grid-eq-2">
            <div class="field"><label class="field-label">活动名称</label><input id="cName" type="text" value="开服福利礼包" /></div>
            <div class="field"><label class="field-label">类型</label>
              <select id="cMode"><option value="word_code">全服共享口令码</option><option value="single_cdk">一码一用批次 CDK</option></select>
            </div>
            <div class="field"><label class="field-label">口令码文本（口令模式）</label><input id="cWord" type="text" placeholder="如 DNF95VIP" /></div>
            <div class="field"><label class="field-label">生成数量（批次模式）</label><input id="cGenCnt" type="number" value="20" /></div>
            <div class="field"><label class="field-label">每账号限领次数</label><input id="cMaxAcct" type="number" value="1" /></div>
            <div class="field"><label class="field-label">全服总限量(0不限)</label><input id="cMaxTot" type="number" value="0" /></div>
            <div class="field"><label class="field-label">金币</label><input id="cGold" type="number" value="0" /></div>
            <div class="field"><label class="field-label">点券</label><input id="cCera" type="number" value="10000" /></div>
            <div class="field"><label class="field-label">代币券</label><input id="cTok" type="number" value="0" /></div>
            <div class="field"><label class="field-label" style="color:#fbbf24;">★ 开通特权卡天数 (0不开通)</label><input id="cPrivDays" type="number" min="0" value="0" /></div>
          </div>
          <div class="card" style="background:var(--bg-panel-alt);margin-bottom:10px;">
            <div class="card-head" style="margin-bottom:4px;">
              <div class="card-title">附带道具 (${state.cdkItems.length})</div>
              <button class="btn btn-sm" id="btnCdkAddItem">+ 添加道具</button>
            </div>
            <div style="font-size:12px;">
              ${state.cdkItems.length === 0 ? '<span style="color:var(--text-dim)">无道具附件</span>' :
                state.cdkItems.map((it, i) => `<span class="badge badge-blue" style="margin:2px;">${esc(it.name || '#' + it.itemId)} ×${it.count} <a href="#" data-cdk-rm="${i}" style="color:#f87171">✕</a></span>`).join('')}
            </div>
          </div>
          <button class="btn btn-primary" id="btnCreateCdk" style="width:100%;">生成 CDK / 口令码</button>
        </div>

        <div class="card">
          <div class="card-title" style="margin-bottom:10px;">已有活动列表 (${camps.length})</div>
          <div class="table-wrap" style="max-height:240px;margin-bottom:12px;">
            <table>
              <thead><tr><th>名称</th><th>模式/口令</th><th>奖励摘要</th><th>已领</th><th>状态</th><th>操作</th></tr></thead>
              <tbody>
                ${camps.length === 0 ? `<tr><td colspan="6" style="text-align:center;color:var(--text-dim);padding:18px;">暂无活动</td></tr>` :
                  camps.map(c => `
                    <tr>
                      <td><strong>${esc(c.name)}</strong></td>
                      <td>${c.mode === 'word_code' ? `<span class="badge badge-blue">${esc(c.wordCode)}</span>` : '批次CDK'}</td>
                      <td style="font-size:11px;">${c.privilegeDays > 0 ? `<span class="badge badge-warn">特权+${c.privilegeDays}天</span> ` : ''}点券:${c.cera} 金币:${c.gold} 道具:${JSON.parse(c.itemsJson || '[]').length}</td>
                      <td>${c.redeemedCount}</td>
                      <td><span class="badge ${c.enabled ? 'badge-online' : 'badge-offline'}">${c.enabled ? '启用' : '停用'}</span></td>
                      <td>
                        ${c.mode === 'single_cdk' ? `<button class="btn btn-sm" data-cdk-codes="${c.id}">看码</button>` : ''}
                        <button class="btn btn-sm" data-cdk-tog="${c.id}" data-dis="${c.enabled ? '1' : '0'}">${c.enabled ? '停用' : '启用'}</button>
                      </td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
          <div class="card-title" style="margin-bottom:8px;">近期兑换流水 (${reds.length})</div>
          <div class="table-wrap" style="max-height:190px;">
            <table>
              <thead><tr><th>时间</th><th>兑换码</th><th>账号 / 角色</th><th>活动</th><th>状态</th></tr></thead>
              <tbody>
                ${reds.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:14px;">暂无兑换记录</td></tr>` :
                  reds.map(r => `
                    <tr>
                      <td style="white-space:nowrap;">${fmtTime(r.createdAt)}</td>
                      <td style="font-family:Consolas,monospace;">${esc(r.code)}</td>
                      <td>${esc(r.account)} / ${esc(r.characterName)}</td>
                      <td>${esc(r.campaignName)}</td>
                      <td><span class="badge ${r.deliveryStatus === 'delivered' ? 'badge-online' : 'badge-danger'}">${esc(r.deliveryStatus)}</span></td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
        </div>
      </div>
    `;
    document.getElementById('btnCdkAddItem').onclick = () => {
      openItemPickerModal(item => {
        const cnt = Number(prompt(`输入【${item.name}】数量：`, '1')) || 1;
        state.cdkItems.push({ itemId: item.id, count: cnt, name: item.name });
        renderCdkPage(box);
      });
    };
    box.querySelectorAll('[data-cdk-rm]').forEach(a => { a.onclick = e => { e.preventDefault(); state.cdkItems.splice(Number(a.dataset.cdkRm), 1); renderCdkPage(box); }; });
    document.getElementById('btnCreateCdk').onclick = async () => {
      const payload = {
        name: document.getElementById('cName').value.trim(),
        mode: document.getElementById('cMode').value,
        wordCode: document.getElementById('cWord').value.trim() || null,
        generateCount: Number(document.getElementById('cGenCnt').value) || 10,
        maxPerAccount: Number(document.getElementById('cMaxAcct').value) || 1,
        maxTotal: Number(document.getElementById('cMaxTot').value) || 0,
        gold: Number(document.getElementById('cGold').value) || 0,
        cera: Number(document.getElementById('cCera').value) || 0,
        tokenCera: Number(document.getElementById('cTok').value) || 0,
        privilegeDays: Number(document.getElementById('cPrivDays').value) || 0,
        items: state.cdkItems
      };
      const r = await api('/api/admin/cdks', { method: 'POST', body: JSON.stringify(payload) });
      if (r?.ok) {
        state.cdkItems = [];
        toast(`创建成功，共生成 ${r.codes.length} 个码`, true);
        openModal('已生成的兑换码（请复制保存）', `<textarea rows="10" style="font-family:Consolas,monospace;">${esc(r.codes.join('\n'))}</textarea>`, null);
        renderCdkPage(box);
      } else toast(r?.error || '创建失败', false);
    };
    box.querySelectorAll('[data-cdk-codes]').forEach(b => {
      b.onclick = async () => {
        const r = await api(`/api/admin/cdks/${b.dataset.cdkCodes}/codes`);
        const codes = r?.codes || [];
        openModal(`批次兑换码 (${codes.length})`, `<textarea rows="12" style="font-family:Consolas,monospace;">${esc(codes.map(x => `${x.code}${x.usedByAccount ? '  [已用:' + x.usedByAccount + ']' : ''}`).join('\n'))}</textarea>`, null);
      };
    });
    box.querySelectorAll('[data-cdk-tog]').forEach(b => {
      b.onclick = async () => {
        await api(`/api/admin/cdks/${b.dataset.cdkTog}/toggle`, { method: 'POST', body: JSON.stringify({ disabled: b.dataset.dis === '1' }) });
        renderCdkPage(box);
      };
    });
  }

  // =========================================================================
  // 模块 7：GM 操作记录 + 封禁管理
  // =========================================================================
  async function renderOpLogPage(box) {
    const [audRes, banRes] = await Promise.all([api('/api/admin/audit?limit=250'), api('/api/admin/bans')]);
    const rows = audRes?.rows || [];
    const bans = banRes?.bans || [];
    box.innerHTML = `
      <div class="page-head"><div><h2>GM 操作记录与封禁管理</h2><div class="sub">完整追溯每一次管理员操作，并管理账号 / IP 封禁列表</div></div></div>
      <div class="card">
        <div class="card-head">
          <div class="card-title">账号 / IP 封禁列表 (${bans.length})</div>
          <div class="form-row">
            <select id="bType" style="width:90px;"><option value="account">账号</option><option value="ip">IP</option></select>
            <input id="bVal" type="text" placeholder="目标账号或 IP" style="width:150px;" />
            <input id="bReason" type="text" placeholder="封禁原因" style="width:150px;" />
            <button class="btn btn-sm btn-danger" id="btnAddBan">立即封禁</button>
          </div>
        </div>
        <div class="table-wrap" style="max-height:175px;">
          <table>
            <thead><tr><th>类型</th><th>目标</th><th>原因</th><th>状态</th><th>操作</th></tr></thead>
            <tbody>
              ${bans.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:14px;">暂无封禁记录</td></tr>` :
                bans.map(b => `
                  <tr>
                    <td>${esc(b.targetType)}</td>
                    <td><strong>${esc(b.targetValue)}</strong></td>
                    <td>${esc(b.reason || '-')}</td>
                    <td><span class="badge ${b.revokedAt ? 'badge-offline' : 'badge-danger'}">${b.revokedAt ? '已解封' : '封禁中'}</span></td>
                    <td>${b.revokedAt ? '-' : `<button class="btn btn-sm" data-unban="${b.id}">解封</button>`}</td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      </div>
      <div class="card">
        <div class="card-title" style="margin-bottom:8px;">GM 审计日志 (${rows.length})</div>
        <div class="table-wrap" style="max-height:360px;">
          <table>
            <thead><tr><th>时间</th><th>管理员</th><th>操作动作</th><th>目标</th><th>详情</th><th>结果</th></tr></thead>
            <tbody>
              ${rows.map(r => `
                <tr>
                  <td style="white-space:nowrap;">${fmtTime(r.utc)}</td>
                  <td>${esc(r.operator)}</td>
                  <td><code>${esc(r.action)}</code></td>
                  <td>${esc(r.target)}</td>
                  <td style="color:var(--text-muted);font-size:11.5px;">${esc(r.detail)}</td>
                  <td><span class="badge ${r.ok ? 'badge-online' : 'badge-danger'}">${r.ok ? 'OK' : 'ERR'}</span></td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnAddBan').onclick = async () => {
      const targetValue = document.getElementById('bVal').value.trim();
      if (!targetValue) return toast('请输入封禁目标', false);
      await api('/api/admin/bans', { method: 'POST', body: JSON.stringify({ targetType: document.getElementById('bType').value, targetValue, reason: document.getElementById('bReason').value.trim() || '违规封禁', durationHours: null }) });
      toast('封禁已生效', true);
      renderOpLogPage(box);
    };
    box.querySelectorAll('[data-unban]').forEach(b => {
      b.onclick = async () => { await api(`/api/admin/bans/${b.dataset.unban}/revoke`, { method: 'POST' }); toast('已解封', true); renderOpLogPage(box); };
    });
  }

  // =========================================================================
  // 初始化 & 全局事件
  // =========================================================================
  document.querySelectorAll('#mainNav .nav-item').forEach(el => {
    el.onclick = () => { state.page = el.dataset.page; renderCurrentPage(); };
  });
  document.getElementById('btnGlobalRefresh').onclick = () => { refreshHealth(); renderCurrentPage(); toast('已刷新', true); };
  document.getElementById('btnTheme').onclick = () => {
    document.body.classList.toggle('theme-light');
    document.getElementById('btnTheme').textContent = document.body.classList.contains('theme-light') ? '🌙 深色' : '☀ 浅色';
  };
  document.getElementById('modalClose').onclick = closeModal;
  document.getElementById('btnLogout').onclick = async () => { await api('/api/admin/logout', { method: 'POST' }); showLogin(); };
  document.getElementById('btnLogin').onclick = async () => {
    const username = document.getElementById('loginUser').value.trim();
    const password = document.getElementById('loginPass').value;
    document.getElementById('loginError').textContent = '';
    const r = await api('/api/admin/login', { method: 'POST', body: JSON.stringify({ username, password }) });
    if (r?.ok) showApp(r.username);
    else document.getElementById('loginError').textContent = r?.error || '登录失败';
  };
  document.getElementById('loginPass').onkeydown = e => { if (e.key === 'Enter') document.getElementById('btnLogin').click(); };

  (async () => {
    const me = await api('/api/admin/me');
    if (me?.ok) showApp(me.username);
    else showLogin();
  })();
})();
