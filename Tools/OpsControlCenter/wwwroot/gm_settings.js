// DNF95 GM v51 — 全服设置 16 大分组完整面板（100% 对齐 DNF90GM + 深度适配 ServerS5A9）
window.GM_SETTINGS_PANELS = [
  { id: 'helper_sell', label: '内辅与售卖', tier: 'live', badge: '混合生效', subtabs: [['native', '玩法设置'], ['helper-loading', '内辅总开关'], ['dlls', 'DLL 与 SHA256']] },
  { id: 'recharge', label: '商城充值', tier: 'live', badge: '实时热生效' },
  { id: 'dungeon_rules', label: '副本规则与承伤', tier: 'live', badge: '实时热生效' },
  { id: 'job_damage', label: '职业伤害配置', tier: 'live', badge: '已持久化' },
  { id: 'account_char', label: '账号与建角', tier: 'live', badge: '实时生效', subtabs: [['native', '注册与建角策略'], ['multi-open', '多开策略'], ['invites', '注册码管理']] },
  { id: 'guild_apply', label: '公会申请', tier: 'live', badge: '实时热生效' },
  { id: 'fatigue', label: '疲劳设置', tier: 'live', badge: '实时热生效' },
  { id: 'epic_drop', label: '史诗掉落', tier: 'live', badge: '实时热生效' },
  { id: 'broadcast', label: '公告播报', tier: 'sched', badge: '实时 + 调度', subtabs: [['announce', '即时公告'], ['native', '播报开关'], ['cdk-announcement', 'CDK 播报'], ['notices', '登录器公告栏'], ['launcher-links', '登录器联系入口'], ['announce-schedule', '定时公告']] },
  { id: 'power_rank', label: '战力排行榜', tier: 'live', badge: '实时统计' },
  { id: 'abyss_rank', label: '深渊排行榜', tier: 'live', badge: '实时统计' },
  { id: 'client_channel', label: '客户端与频道', tier: 'live', badge: '实时控制', subtabs: [['server-name', '服务器与进程'], ['channel-policy', '频道策略']] },
  { id: 'raid_rules', label: '团本规则', tier: 'live', badge: '实时热生效' },
  { id: 'inherit', label: '装备继承', tier: 'live', badge: '实时热生效' },
  { id: 'privilege', label: '特权卡', tier: 'live', badge: '实时热生效' },
  { id: 'fruit_machine', label: '幸运水果机', tier: 'live', badge: '实时热生效' },
  { id: 'wipe', label: '全服删档', tier: 'live', badge: '高危维护' }
];

window.renderSettingsModule = async function (container, gm) {
  const activeId = gm.state.settingsSub || 'helper_sell';
  const meta = window.GM_SETTINGS_PANELS.find(p => p.id === activeId) || window.GM_SETTINGS_PANELS[0];
  if (meta.subtabs && (!gm.state.settingsSubTab || !meta.subtabs.some(t => t[0] === gm.state.settingsSubTab))) {
    gm.state.settingsSubTab = meta.subtabs[0][0];
  }

  container.innerHTML = `
    <div class="page-head">
      <div>
        <h2>全服设置</h2>
        <div class="page-sub">16 项完整运维与玩法规则分组；支持版本冲突保护、实时热更新与插件扩展配置持久化。</div>
      </div>
      <div class="page-actions">
        <button class="btn btn-success btn-sm" id="btnApply90Preset">载入「轮回90」开服实配</button>
        <button class="btn btn-sm" id="btnReloadOps">重新读取</button>
      </div>
    </div>
    <div class="settings-layout">
      <div class="settings-nav" id="settingsNav">
        ${window.GM_SETTINGS_PANELS.map(p => `
          <div class="settings-pill ${p.id === activeId ? 'active' : ''}" data-sub="${p.id}">
            <span>${gm.esc(p.label)}</span>
            <span class="sp-dot ${p.tier}" title="${gm.esc(p.badge)}"></span>
          </div>
        `).join('')}
      </div>
      <div class="settings-pane">
        ${meta.subtabs ? `
          <div class="tab-strip" id="settingsSubTabs">
            ${meta.subtabs.map(([tid, tlabel]) => `
              <button class="tab-btn ${gm.state.settingsSubTab === tid ? 'active' : ''}" data-stab="${tid}">${gm.esc(tlabel)}</button>
            `).join('')}
          </div>
        ` : ''}
        <div class="card" id="settingsPane"><div class="card-hint">正在加载配置…</div></div>
      </div>
    </div>
  `;

  container.querySelectorAll('#settingsNav .settings-pill').forEach(el => {
    el.onclick = () => {
      gm.state.settingsSub = el.dataset.sub;
      gm.state.settingsSubTab = null;
      window.renderSettingsModule(container, gm);
    };
  });
  container.querySelectorAll('#settingsSubTabs .tab-btn').forEach(b => {
    b.onclick = () => {
      gm.state.settingsSubTab = b.dataset.stab;
      window.renderSettingsModule(container, gm);
    };
  });
  document.getElementById('btnReloadOps').onclick = async () => {
    gm.state.opsRulesCache = null;
    await window.renderSettingsModule(container, gm);
    gm.toast('已重新读取服务端最新配置', true);
  };
  document.getElementById('btnApply90Preset').onclick = async () => {
    if (!confirm('确认将「轮回90」全套开服实配写入服务端 ops-rules？')) return;
    const loaded = await ensureOpsRules(gm, true);
    if (!loaded || !loaded.preset90Samsara) return gm.toast('无法获取服务端配置，请确认 DfoServer 正在运行', false);
    if (await saveOpsRules(gm, loaded.preset90Samsara)) await window.renderSettingsModule(container, gm);
  };

  await renderSingleSettingsPanel(document.getElementById('settingsPane'), activeId, gm.state.settingsSubTab, gm);
};

async function ensureOpsRules(gm, force = false) {
  if (!force && gm.state.opsRulesCache) return gm.state.opsRulesCache;
  const r = await gm.api('/api/admin/gm/configurations/ops-rules');
  if (r && r.ok && r.data) {
    const cfg = r.data.configuration;
    cfg.helperSettings = cfg.helperSettings || { autoFire: true, abyssLoop: true, quickWarp: true, autoPickup: true };
    cfg.rechargeSettings = cfg.rechargeSettings || { enabled: false, url: '' };
    cfg.dungeonRules = cfg.dungeonRules || [];
    cfg.jobDamageRules = cfg.jobDamageRules || [];
    cfg.epicTitleBonuses = cfg.epicTitleBonuses || [];
    gm.state.opsRulesCache = r.data;
    return r.data;
  }
  return null;
}

async function saveOpsRules(gm, newConfig) {
  const cur = await ensureOpsRules(gm, true);
  if (!cur) { gm.toast('游戏服务端未运行，无法保存全服设置', false); return false; }
  const r = await gm.api('/api/admin/gm/configurations/ops-rules', {
    method: 'POST',
    body: JSON.stringify({ expectedRevision: cur.revision, configuration: newConfig, confirm: true })
  });
  if (r && r.ok) {
    gm.state.opsRulesCache = r.data;
    gm.toast('全服设置已保存并热生效', true);
    gm.logOp('保存全服设置 -> OK (rev=' + (r.data?.revision ?? '?') + ')');
    return true;
  }
  gm.toast('保存失败: ' + (r?.error || '未知错误'), false);
  return false;
}

async function loadDomain(gm, domain) {
  const r = await gm.api('/api/admin/gm-ext/domains/' + encodeURIComponent(domain));
  return r?.ok ? r : null;
}

async function saveDomain(gm, domain, expectedRevision, content, okMsg = '配置已保存') {
  const r = await gm.api('/api/admin/gm-ext/domains/' + encodeURIComponent(domain), {
    method: 'POST',
    body: JSON.stringify({ expectedRevision, content })
  });
  if (r?.ok) {
    gm.toast(`${okMsg}（rev ${r.revision}）`, true);
    gm.logOp(`保存域配置 ${domain} -> OK (rev=${r.revision})`);
    return r;
  }
  gm.toast('保存失败: ' + (r?.error || '版本冲突或网络错误'), false);
  return null;
}

function toggleHtml(id, title, desc, checked, badgeHtml = '') {
  return `
    <div class="toggle-row">
      <div>
        <div class="t-title">${title}${badgeHtml}</div>
        <div class="t-desc">${desc}</div>
      </div>
      <label class="switch"><input type="checkbox" id="${id}" ${checked ? 'checked' : ''}><span class="slider"></span></label>
    </div>
  `;
}

function tierBadge(type, text) {
  const cls = type === 'live' ? 'badge-live' : (type === 'sched' ? 'badge-sched' : 'badge-hook');
  return `<span class="badge ${cls}">${text}</span>`;
}

async function renderSingleSettingsPanel(pane, sub, stab, gm) {
  const needsOps = (sub === 'helper_sell' && stab === 'native') ||
    ['recharge', 'dungeon_rules', 'job_damage', 'guild_apply', 'fatigue', 'epic_drop', 'raid_rules', 'inherit', 'privilege'].includes(sub) ||
    (sub === 'account_char' && stab === 'native') ||
    (sub === 'broadcast' && stab === 'native');

  const opsData = needsOps ? await ensureOpsRules(gm, false) : null;
  const cfg = opsData?.configuration;

  if (needsOps && !cfg) {
    pane.innerHTML = `<div class="warn-banner">游戏服务端（DfoServer）当前未运行或 GM 端口 23103 不可达，请先前往「客户端与频道」启动服务端。</div>`;
    return;
  }

  // ==================== 1. 内辅与售卖 ====================
  if (sub === 'helper_sell') {
    if (stab === 'helper-loading') {
      const env = await loadDomain(gm, 'helper-loading');
      const c = env?.content || { enabled: true };
      pane.innerHTML = `
        <div class="card-head">
          <div class="card-title">内辅总开关 ${tierBadge('hook', '已持久化·待插件接入')}</div>
          <span class="card-hint mono">rev ${env?.revision ?? 1}</span>
        </div>
        <div class="info-banner">默认开启。关闭后，配套客户端/登录器在下次启动游戏时不再加载内辅插件，游戏内不显示内辅界面。</div>
        ${toggleHtml('swHelperLoading', '启用内辅（总开关）', '控制客户端 Plugin 内辅模块的全局加载授权。', c.enabled !== false)}
        <div class="form-row" style="justify-content:flex-end;margin-top:12px;">
          <button class="btn btn-primary" id="btnSaveHL">保存总开关</button>
        </div>
      `;
      document.getElementById('btnSaveHL').onclick = async () => {
        await saveDomain(gm, 'helper-loading', env?.revision, { enabled: document.getElementById('swHelperLoading').checked }, '内辅总开关已保存');
      };
      return;
    }

    if (stab === 'dlls') {
      const env = await loadDomain(gm, 'dlls');
      const items = (env?.content?.items || []).map(x => ({ ...x }));
      const redraw = () => {
        pane.innerHTML = `
          <div class="card-head">
            <div class="card-title">客户端 Plugin DLL 名称与 SHA256 白名单 ${tierBadge('hook', '登录器校验')}</div>
            <div class="form-row">
              <button class="btn btn-sm" id="btnDllRestore">补回默认 DLL</button>
              <button class="btn btn-sm btn-primary" id="btnDllAdd">+ 新增 DLL</button>
            </div>
          </div>
          <div class="info-banner">插件统一放在游戏目录 <code>Plugin</code> 文件夹。仅加载后台启用且 SHA256 匹配的文件（最多 50 条），防止玩家私自注入非授权 DLL。</div>
          <div class="table-wrap" style="max-height:360px;">
            <table>
              <thead><tr><th style="width:170px;">DLL 名称</th><th>SHA256 摘要（留空表示暂不锁定摘要）</th><th style="width:65px;">启用</th><th style="width:140px;">备注</th><th style="width:70px;">操作</th></tr></thead>
              <tbody>
                ${items.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:20px;">当前清单为空，可点击「补回默认 DLL」</td></tr>` :
                  items.map((it, i) => `
                    <tr>
                      <td><input type="text" class="mono" value="${gm.esc(it.name || '')}" data-dll-f="${i}:name" ${it.required ? 'readonly' : ''} /></td>
                      <td><input type="text" class="mono" value="${gm.esc(it.sha256 || '')}" placeholder="64 位十六进制 SHA256" data-dll-f="${i}:sha256" /></td>
                      <td><input type="checkbox" ${it.enabled !== false ? 'checked' : ''} data-dll-chk="${i}" ${it.required ? 'disabled' : ''} /></td>
                      <td><input type="text" value="${gm.esc(it.note || '')}" data-dll-f="${i}:note" /></td>
                      <td>${it.required ? '<span class="badge badge-muted">必需</span>' : `<button class="btn btn-xs btn-danger" data-dll-rm="${i}">移除</button>`}</td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
          <div class="form-row" style="justify-content:space-between;margin-top:12px;">
            <span class="card-hint mono">共 ${items.length} / 50 项 · rev ${env?.revision ?? 1}</span>
            <button class="btn btn-primary" id="btnDllSave">保存 DLL 清单</button>
          </div>
        `;
        pane.querySelectorAll('[data-dll-f]').forEach(inp => {
          inp.onchange = () => { const [i, f] = inp.dataset.dllF.split(':'); items[Number(i)][f] = inp.value.trim(); };
        });
        pane.querySelectorAll('[data-dll-chk]').forEach(chk => {
          chk.onchange = () => { items[Number(chk.dataset.dllChk)].enabled = chk.checked; };
        });
        pane.querySelectorAll('[data-dll-rm]').forEach(b => {
          b.onclick = () => { items.splice(Number(b.dataset.dllRm), 1); redraw(); };
        });
        document.getElementById('btnDllAdd').onclick = () => {
          if (items.length >= 50) return gm.toast('最多配置 50 条 DLL 规则', false);
          items.push({ name: 'CustomPlugin.dll', sha256: '', enabled: true, required: false, note: '自定义插件' });
          redraw();
        };
        document.getElementById('btnDllRestore').onclick = async () => {
          const defRes = await gm.api('/api/admin/gm-ext/dlls/defaults');
          const defs = defRes?.items || [];
          let added = 0;
          defs.forEach(d => {
            if (!items.some(x => (x.name || '').toLowerCase() === d.name.toLowerCase())) { items.push({ ...d }); added++; }
          });
          gm.toast(added ? `已补回 ${added} 项默认 DLL，请点击保存` : '默认 DLL 均已在清单中', true);
          redraw();
        };
        document.getElementById('btnDllSave').onclick = async () => {
          const names = new Set();
          for (const it of items) {
            if (!it.name) return gm.toast('DLL 名称不能为空', false);
            const low = it.name.toLowerCase();
            if (names.has(low)) return gm.toast('DLL 名称重复: ' + it.name, false);
            names.add(low);
            if (it.sha256 && !/^[0-9a-fA-F]{64}$/.test(it.sha256)) return gm.toast(`${it.name} 的 SHA256 须为 64 位十六进制`, false);
          }
          const saved = await saveDomain(gm, 'dlls', env?.revision, { items }, 'DLL 白名单已保存');
          if (saved) renderSingleSettingsPanel(pane, sub, stab, gm);
        };
      };
      redraw();
      return;
    }

    // 玩法设置 (native)
    const hs = cfg.helperSettings, ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">内辅与售卖 · 玩法设置 ${tierBadge('live', '实时热生效')}</div>
        <span class="card-hint mono">ops-rules rev ${opsData.revision}</span>
      </div>
      ${toggleHtml('swAutoFire', '允许内辅连发', '同步给登录器与 95JP 内置 AutoFire 连发模块。', hs.autoFire)}
      ${toggleHtml('swAbyssLoop', '允许助手深渊循环（无限深渊）', '单人深渊完成过门后返回首房重新刷怪，门票与疲劳照常扣除。', hs.abyssLoop)}
      ${toggleHtml('swQuickWarp', '允许助手快捷顺图', '控制 Alt + 方向键快捷顺图；正常走门不受此开关影响。', hs.quickWarp)}
      ${toggleHtml('swAutoPickup', '允许助手自动拾取', '允许玩家自行开启自动拾取并筛选拾取品质。', hs.autoPickup)}
      ${toggleHtml('swAvatarSell', '允许售卖时装', '装扮栏内每件售价 1 金币；锁定、过期及已穿戴时装不可出售。', ss.npcAvatarSell, tierBadge('live', 'DfoServer 实装'))}
      ${toggleHtml('swPetSell', '允许售卖宠物', '宠物栏内每件售价 1 金币；锁定、过期及出战宠物不可出售。', ss.npcPetSell, tierBadge('live', 'DfoServer 实装'))}
      ${toggleHtml('swMailDiscard', '允许玩家删除含附件邮件', '确认删除后，未领取的附件与金币一并丢弃；关闭后须先领取附件。', ss.allowMailDiscard !== false)}
      ${toggleHtml('swDragonRobe', '启用神器龙袍 1~4 期完整特效', '开启全职业 56 套龙袍骑乘/变形（Alt+2 / /骑乘）与战斗形态（Alt+1 / Alt+3 / /变身）。', ss.dragonRobeEffectsEnabled !== false, tierBadge('live', 'DfoServer 实装'))}
      <div class="form-row" style="justify-content:flex-end;margin-top:14px;">
        <button class="btn btn-primary" id="btnSaveHelperSell">保存设置</button>
      </div>
    `;
    document.getElementById('btnSaveHelperSell').onclick = async () => {
      cfg.helperSettings = {
        autoFire: document.getElementById('swAutoFire').checked,
        abyssLoop: document.getElementById('swAbyssLoop').checked,
        quickWarp: document.getElementById('swQuickWarp').checked,
        autoPickup: document.getElementById('swAutoPickup').checked
      };
      cfg.serverSettings.npcAvatarSell = document.getElementById('swAvatarSell').checked;
      cfg.serverSettings.npcPetSell = document.getElementById('swPetSell').checked;
      cfg.serverSettings.allowMailDiscard = document.getElementById('swMailDiscard').checked;
      cfg.serverSettings.dragonRobeEffectsEnabled = document.getElementById('swDragonRobe').checked;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 2. 商城充值 ====================
  if (sub === 'recharge') {
    const rc = cfg.rechargeSettings, ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">商城充值与礼包策略 ${tierBadge('live', '实时热生效')}</div></div>
      <div class="info-banner">安全基线：DfoServer 启动时已关闭自助模拟充值（<code>--allow-free-recharge Off</code>），点券/代币券统一经由本 GM 工作台、CDK 或活动排期发放。</div>
      ${toggleHtml('swCrossJobPkg', '允许购买其他职业的礼包', '开启后可跨职业购买商城礼包；礼包内物品穿戴与使用条件仍按原规则校验。', !!ss.allowCrossJobPackage)}
      ${toggleHtml('swRechargeOn', '启用自定义充值入口', '商城充值按钮用系统默认浏览器打开下方网址（仅控制跳转，不处理支付）。', !!rc.enabled)}
      <div class="field" style="margin-top:12px;">
        <label class="field-label">自定义充值网址（HTTP / HTTPS，最长 2048 字节）</label>
        <input id="inpRechargeUrl" type="text" value="${gm.esc(rc.url || '')}" placeholder="https://pay.example.com" />
      </div>
      <div class="form-row" style="justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveRecharge">保存设置</button></div>
    `;
    document.getElementById('btnSaveRecharge').onclick = async () => {
      const url = document.getElementById('inpRechargeUrl').value.trim();
      if (url && !/^https?:\/\//i.test(url)) return gm.toast('充值网址必须以 http:// 或 https:// 开头', false);
      cfg.serverSettings.allowCrossJobPackage = document.getElementById('swCrossJobPkg').checked;
      cfg.rechargeSettings = { enabled: document.getElementById('swRechargeOn').checked, url };
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 3. 副本规则与承伤 ====================
  if (sub === 'dungeon_rules') {
    const ss = cfg.serverSettings;
    const rules = cfg.dungeonRules || [];
    const q = (gm.state.dgnRuleFilter || '').trim().toLowerCase();
    const filtered = rules.map((r, i) => ({ r, i })).filter(({ r }) => !q || String(r.dungeonId).includes(q) || (r.name || '').toLowerCase().includes(q));
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">副本规则与承伤 ${tierBadge('live', '实时热生效')}</div>
        <button class="btn btn-sm btn-primary" id="btnAddDgnRule">+ 添加副本规则</button>
      </div>
      <div class="card card-alt compact">
        <div class="grid-2" style="align-items:center;">
          <div class="field" style="margin:0;">
            <label class="field-label">全局怪物承伤（0–10000%，0=免疫，100%=原伤，轮回90默认 70%）</label>
            <input id="inpMonsterDmg" type="number" min="0" max="10000" value="${ss.monsterDamagePercent}" />
          </div>
          <div class="card-hint">指定副本优先，未指定时继承全局承伤；单副本 100% 即原伤害，不与全局叠乘。最多配置 128 条。</div>
        </div>
      </div>
      <div class="form-row" style="margin-bottom:8px;">
        <input id="inpDgnSearch" type="text" placeholder="搜索副本名称或 ID…" value="${gm.esc(gm.state.dgnRuleFilter || '')}" style="max-width:240px;" />
        <span class="card-hint">已配置 ${rules.length} / 128 个副本规则</span>
      </div>
      <div class="table-wrap" style="max-height:300px;">
        <table>
          <thead><tr><th>副本 / ID</th><th>角色 日/周</th><th>账号 日/周</th><th>入场金币</th><th>门票 ID×数</th><th>承伤%</th><th style="width:68px;">操作</th></tr></thead>
          <tbody>
            ${filtered.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-3);padding:22px;">暂无指定副本规则，未配置副本继承全局规则</td></tr>` :
              filtered.map(({ r, i }) => `
                <tr>
                  <td><strong>${gm.esc(r.name || '副本')}</strong> <span class="item-id">#${r.dungeonId}</span></td>
                  <td class="mono">${r.charDailyLimit || '不限'} / ${r.charWeeklyLimit || '不限'}</td>
                  <td class="mono">${r.accountDailyLimit || '不限'} / ${r.accountWeeklyLimit || '不限'}</td>
                  <td class="mono">${Number(r.entryGold || 0).toLocaleString()}</td>
                  <td class="mono">${r.ticketItemId > 0 ? `${r.ticketItemId} × ${r.ticketCount}` : '—'}</td>
                  <td class="mono">${r.monsterDamagePercent}%</td>
                  <td><button class="btn btn-xs btn-danger" data-del-dgn="${i}">删除</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
      <div class="form-row" style="justify-content:flex-end;margin-top:12px;">
        <button class="btn btn-primary" id="btnSaveDgnRules">保存副本规则</button>
      </div>
    `;
    document.getElementById('inpDgnSearch').oninput = e => { gm.state.dgnRuleFilter = e.target.value; renderSingleSettingsPanel(pane, sub, stab, gm); };
    pane.querySelectorAll('[data-del-dgn]').forEach(b => {
      b.onclick = () => { cfg.dungeonRules.splice(Number(b.dataset.delDgn), 1); renderSingleSettingsPanel(pane, sub, stab, gm); };
    });
    document.getElementById('btnAddDgnRule').onclick = () => {
      if (cfg.dungeonRules.length >= 128) return gm.toast('最多配置 128 个副本规则', false);
      gm.openModal('添加指定副本覆盖规则', `
        <div class="grid-2">
          <div class="field"><label class="field-label">副本 ID</label><input id="mDgnId" type="number" value="530" /></div>
          <div class="field"><label class="field-label">副本备注名</label><input id="mDgnName" type="text" value="自定义副本" /></div>
          <div class="field"><label class="field-label">角色每日上限（0 不限）</label><input id="mDgnCD" type="number" value="0" /></div>
          <div class="field"><label class="field-label">角色每周上限（0 不限）</label><input id="mDgnCW" type="number" value="0" /></div>
          <div class="field"><label class="field-label">账号每日上限（0 不限）</label><input id="mDgnAD" type="number" value="0" /></div>
          <div class="field"><label class="field-label">账号每周上限（0 不限）</label><input id="mDgnAW" type="number" value="0" /></div>
          <div class="field"><label class="field-label">入场金币</label><input id="mDgnGold" type="number" value="0" /></div>
          <div class="field"><label class="field-label">单副本承伤 %（0–10000）</label><input id="mDgnPct" type="number" value="70" /></div>
          <div class="field"><label class="field-label">门票道具 ID（0 无）</label><input id="mDgnTid" type="number" value="0" /></div>
          <div class="field"><label class="field-label">门票扣除数量</label><input id="mDgnTcnt" type="number" value="0" /></div>
        </div>
      `, () => {
        const id = Number(document.getElementById('mDgnId').value);
        if (!id || id <= 0) return gm.toast('请输入有效副本 ID', false);
        cfg.dungeonRules.push({
          dungeonId: id, name: document.getElementById('mDgnName').value.trim() || `副本#${id}`,
          charDailyLimit: Number(document.getElementById('mDgnCD').value) || 0,
          charWeeklyLimit: Number(document.getElementById('mDgnCW').value) || 0,
          accountDailyLimit: Number(document.getElementById('mDgnAD').value) || 0,
          accountWeeklyLimit: Number(document.getElementById('mDgnAW').value) || 0,
          entryGold: Number(document.getElementById('mDgnGold').value) || 0,
          ticketItemId: Number(document.getElementById('mDgnTid').value) || 0,
          ticketCount: Number(document.getElementById('mDgnTcnt').value) || 0,
          keepMaterialId: 0,
          monsterDamagePercent: Math.max(0, Math.min(10000, Number(document.getElementById('mDgnPct').value) || 100))
        });
        gm.closeModal();
        renderSingleSettingsPanel(pane, sub, stab, gm);
      }, '加入列表');
    };
    document.getElementById('btnSaveDgnRules').onclick = async () => {
      cfg.serverSettings.monsterDamagePercent = Math.max(0, Math.min(10000, Number(document.getElementById('inpMonsterDmg').value) || 70));
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 4. 职业伤害配置 ====================
  if (sub === 'job_damage') {
    const list = cfg.jobDamageRules || [];
    const profOptions = gm.getProfessionFlatList ? gm.getProfessionFlatList() : [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">职业伤害配置 ${tierBadge('live', '已持久化')}</div>
        <button class="btn btn-sm btn-primary" id="btnAddJobDmg">+ 添加职业倍率</button>
      </div>
      <div class="info-banner">读取当前服务端 PVF 职业目录，转职及其一觉/二觉共用一条倍率（100% 为原始伤害，最多配置 128 项）。</div>
      <div class="table-wrap" style="max-height:340px;">
        <table>
          <thead><tr><th>基础职业 Job</th><th>转职分支</th><th>职业名称</th><th style="width:130px;">伤害倍率 (%)</th><th style="width:72px;">操作</th></tr></thead>
          <tbody>
            ${list.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:24px;">所有职业默认 100% 原始伤害</td></tr>` :
              list.map((r, i) => `
                <tr>
                  <td class="mono">${r.job}</td>
                  <td class="mono">${r.growType}</td>
                  <td><strong>${gm.esc(r.name)}</strong></td>
                  <td><input type="number" min="0" max="10000" value="${r.damagePercent}" data-jd-idx="${i}" /></td>
                  <td><button class="btn btn-xs btn-danger" data-del-jd="${i}">移除</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
      <div class="form-row" style="justify-content:flex-end;margin-top:12px;"><button class="btn btn-primary" id="btnSaveJobDmg">保存职业伤害配置</button></div>
    `;
    pane.querySelectorAll('[data-jd-idx]').forEach(inp => { inp.onchange = () => { cfg.jobDamageRules[Number(inp.dataset.jdIdx)].damagePercent = Math.max(0, Number(inp.value) || 100); }; });
    pane.querySelectorAll('[data-del-jd]').forEach(b => { b.onclick = () => { cfg.jobDamageRules.splice(Number(b.dataset.delJd), 1); renderSingleSettingsPanel(pane, sub, stab, gm); }; });
    document.getElementById('btnAddJobDmg').onclick = () => {
      if (cfg.jobDamageRules.length >= 128) return gm.toast('最多配置 128 条职业倍率', false);
      const selHtml = profOptions.length > 0
        ? `<div class="field"><label class="field-label">从 PVF 职业目录快速选择</label><select id="mJdPreset"><option value="">— 手动填写 —</option>${profOptions.map(p => `<option value="${p.job}:${p.branch}:${gm.esc(p.label)}">${gm.esc(p.label)} (Job ${p.job} / 分支 ${p.branch})</option>`).join('')}</select></div>`
        : '';
      gm.openModal('添加职业伤害倍率', `
        ${selHtml}
        <div class="grid-2">
          <div class="field"><label class="field-label">基础职业 Job (0–15)</label><input id="mJdJob" type="number" value="0" /></div>
          <div class="field"><label class="field-label">转职分支 GrowType (0–5)</label><input id="mJdGrow" type="number" value="1" /></div>
          <div class="field"><label class="field-label">职业名称</label><input id="mJdName" type="text" value="剑魂" /></div>
          <div class="field"><label class="field-label">伤害倍率 (%)</label><input id="mJdPct" type="number" value="110" /></div>
        </div>
      `, () => {
        cfg.jobDamageRules.push({
          job: Number(document.getElementById('mJdJob').value) || 0,
          growType: Number(document.getElementById('mJdGrow').value) || 0,
          name: document.getElementById('mJdName').value.trim() || '自定义职业',
          damagePercent: Math.max(0, Number(document.getElementById('mJdPct').value) || 100)
        });
        gm.closeModal();
        renderSingleSettingsPanel(pane, sub, stab, gm);
      }, '加入列表');
      const presetSel = document.getElementById('mJdPreset');
      if (presetSel) {
        presetSel.onchange = () => {
          if (!presetSel.value) return;
          const [j, b, ...rest] = presetSel.value.split(':');
          document.getElementById('mJdJob').value = j;
          document.getElementById('mJdGrow').value = b;
          document.getElementById('mJdName').value = rest.join(':');
        };
      }
    };
    document.getElementById('btnSaveJobDmg').onclick = () => saveOpsRules(gm, cfg);
    return;
  }

  // ==================== 5. 账号与建角 ====================
  if (sub === 'account_char') {
    const polRes = await gm.api('/api/admin/register-policy');
    const pol = polRes?.policy || { mode: 'open', maxPerIp: 1, bonusEnabled: true, bonusPoints: 1000, bonusCurrency: 'cera', multiOpenEnabled: false };

    if (stab === 'multi-open') {
      pane.innerHTML = `
        <div class="card-head"><div class="card-title">多开策略 ${tierBadge('live', '已持久化')}</div></div>
        ${toggleHtml('swMultiOpen', '允许同机器多开游戏客户端', '控制单台玩家电脑是否允许同时运行多个 DNF95 客户端实例（由登录器读取校验）。', !!pol.multiOpenEnabled)}
        <div class="form-row" style="justify-content:flex-end;margin-top:12px;">
          <button class="btn btn-primary" id="btnSaveMO">保存多开策略</button>
        </div>
      `;
      document.getElementById('btnSaveMO').onclick = async () => {
        const r = await gm.api('/api/admin/register-policy', {
          method: 'POST', body: JSON.stringify({ ...pol, multiOpenEnabled: document.getElementById('swMultiOpen').checked })
        });
        gm.toast(r?.ok ? '多开策略已保存' : '保存失败', !!r?.ok);
      };
      return;
    }

    if (stab === 'invites') {
      const invRes = await gm.api('/api/admin/invites');
      const invites = invRes?.invites || [];
      const fSt = gm.state.invFilter || 'all';
      const rows = invites.filter(iv => fSt === 'all' ? true : (fSt === 'active' ? !iv.disabled && iv.usedCount < iv.maxUses : iv.disabled || iv.usedCount >= iv.maxUses));
      pane.innerHTML = `
        <div class="card-head">
          <div class="card-title">注册码 / 邀请码管理 ${tierBadge('live', '实时生效')} <span class="card-hint">共 ${invites.length} 条</span></div>
          <div class="form-row">
            <select id="selInvFilter" style="width:110px;">
              <option value="all" ${fSt === 'all' ? 'selected' : ''}>全部状态</option>
              <option value="active" ${fSt === 'active' ? 'selected' : ''}>可用中</option>
              <option value="done" ${fSt === 'done' ? 'selected' : ''}>已用完/禁用</option>
            </select>
            <button class="btn btn-sm" id="btnExpInv">导出 TXT</button>
            <button class="btn btn-sm btn-primary" id="btnNewInvite">+ 批量生成 (1–200)</button>
          </div>
        </div>
        <div class="table-wrap" style="max-height:360px;">
          <table>
            <thead><tr><th>注册码</th><th>已用 / 上限</th><th>备注</th><th>状态</th><th style="width:130px;">操作</th></tr></thead>
            <tbody>
              ${rows.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-3);padding:20px;">暂无注册码</td></tr>` :
                rows.map(iv => `
                  <tr>
                    <td class="mono" style="font-weight:600;">${gm.esc(iv.code)}</td>
                    <td class="mono">${iv.usedCount} / ${iv.maxUses}</td>
                    <td>${gm.esc(iv.note || '—')}</td>
                    <td><span class="badge ${iv.disabled ? 'badge-danger' : (iv.usedCount >= iv.maxUses ? 'badge-muted' : 'badge-live')}">${iv.disabled ? '已作废' : (iv.usedCount >= iv.maxUses ? '已用完' : '可用')}</span></td>
                    <td>
                      <button class="btn btn-xs" data-inv-tog="${gm.esc(iv.code)}" data-dis="${iv.disabled ? '0' : '1'}">${iv.disabled ? '启用' : '作废'}</button>
                      <button class="btn btn-xs btn-danger" data-inv-del="${gm.esc(iv.code)}">删除</button>
                    </td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      `;
      document.getElementById('selInvFilter').onchange = e => { gm.state.invFilter = e.target.value; renderSingleSettingsPanel(pane, sub, stab, gm); };
      document.getElementById('btnExpInv').onclick = () => {
        const text = rows.map(iv => `${iv.code}\t${iv.usedCount}/${iv.maxUses}\t${iv.disabled ? '已作废' : '可用'}\t${iv.note || ''}`).join('\n');
        gm.downloadText('registration_codes.txt', text || '无记录');
      };
      document.getElementById('btnNewInvite').onclick = () => {
        gm.openModal('批量生成注册码', `
          <div class="grid-2">
            <div class="field"><label class="field-label">生成数量（1–200）</label><input id="mInvCnt" type="number" min="1" max="200" value="10" /></div>
            <div class="field"><label class="field-label">单码可用次数</label><input id="mInvMax" type="number" min="1" value="1" /></div>
          </div>
          <div class="field"><label class="field-label">自定义专属码（留空随机生成）</label><input id="mInvCustom" type="text" placeholder="如 VIP2026" /></div>
          <div class="field"><label class="field-label">备注</label><input id="mInvNote" type="text" value="开服邀请" /></div>
        `, async () => {
          const res = await gm.api('/api/admin/invites', {
            method: 'POST',
            body: JSON.stringify({
              count: Number(document.getElementById('mInvCnt').value) || 1,
              maxUses: Number(document.getElementById('mInvMax').value) || 1,
              customCode: document.getElementById('mInvCustom').value.trim() || null,
              note: document.getElementById('mInvNote').value.trim()
            })
          });
          if (res?.ok) {
            gm.closeModal();
            gm.toast(`已生成 ${res.codes.length} 个注册码`, true);
            gm.openModal('已生成的注册码', `<textarea rows="10" class="mono">${gm.esc(res.codes.join('\n'))}</textarea>`, null);
            renderSingleSettingsPanel(pane, sub, stab, gm);
          }
        }, '确认生成');
      };
      pane.querySelectorAll('[data-inv-tog]').forEach(b => {
        b.onclick = async () => {
          await gm.api(`/api/admin/invites/${encodeURIComponent(b.dataset.invTog)}/toggle`, { method: 'POST', body: JSON.stringify({ disabled: b.dataset.dis === '1' }) });
          renderSingleSettingsPanel(pane, sub, stab, gm);
        };
      });
      pane.querySelectorAll('[data-inv-del]').forEach(b => {
        b.onclick = async () => {
          if (!confirm(`确认删除注册码 ${b.dataset.invDel}？`)) return;
          await gm.api(`/api/admin/invites/${encodeURIComponent(b.dataset.invDel)}`, { method: 'DELETE' });
          renderSingleSettingsPanel(pane, sub, stab, gm);
        };
      });
      return;
    }

    // native: 注册限制 + 注册赠送 + 每日建角上限
    const ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">注册限制 · 注册赠送 · 每日建角上限 ${tierBadge('live', '实时生效')}</div></div>
      <div class="grid-3">
        <div class="field"><label class="field-label">注册模式</label>
          <select id="selRegMode">
            <option value="open" ${pol.mode === 'open' ? 'selected' : ''}>开放注册 (open)</option>
            <option value="invite" ${pol.mode === 'invite' ? 'selected' : ''}>要求注册码 (invite)</option>
            <option value="closed" ${pol.mode === 'closed' ? 'selected' : ''}>关闭玩家注册 (closed)</option>
          </select>
        </div>
        <div class="field"><label class="field-label">每 IP 最大注册账号数（0 不限）</label><input id="inpMaxIp" type="number" min="0" value="${pol.maxPerIp}" /></div>
        <div class="field"><label class="field-label">单账号每日建角上限（-1 不限 / 0 暂停 / 1–100）</label><input id="inpDailyChar" type="number" min="-1" max="100" value="${ss.dailyCharacterLimit}" /></div>
      </div>
      ${toggleHtml('chkRegBonusOn', '启用注册赠送（新手礼）', '新玩家注册并创建角色后，可在登录器或游戏内输入 /新手礼 一键领取。', !!pol.bonusEnabled)}
      <div class="grid-2" style="margin-top:10px;">
        <div class="field"><label class="field-label">赠送数量</label><input id="inpRegBonus" type="number" min="1" value="${pol.bonusPoints}" /></div>
        <div class="field"><label class="field-label">赠送币种</label>
          <select id="selRegCur">
            <option value="cera" ${pol.bonusCurrency === 'cera' ? 'selected' : ''}>点券 (cera)</option>
            <option value="token_cera" ${pol.bonusCurrency !== 'cera' ? 'selected' : ''}>代币券 (token_cera)</option>
          </select>
        </div>
      </div>
      <div class="form-row" style="justify-content:flex-end;margin-top:10px;"><button class="btn btn-primary" id="btnSaveRegPol">保存账号与建角策略</button></div>
    `;
    document.getElementById('btnSaveRegPol').onclick = async () => {
      const nextPol = {
        mode: document.getElementById('selRegMode').value,
        maxPerIp: Math.max(0, Number(document.getElementById('inpMaxIp').value) || 0),
        bonusEnabled: document.getElementById('chkRegBonusOn').checked,
        bonusPoints: Math.max(1, Number(document.getElementById('inpRegBonus').value) || 1),
        bonusCurrency: document.getElementById('selRegCur').value,
        multiOpenEnabled: !!pol.multiOpenEnabled
      };
      await gm.api('/api/admin/register-policy', { method: 'POST', body: JSON.stringify(nextPol) });
      cfg.serverSettings.dailyCharacterLimit = Number(document.getElementById('inpDailyChar').value);
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 6. 公会申请 ====================
  if (sub === 'guild_apply') {
    const ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">公会申请与退会限制 ${tierBadge('live', '实时热生效')}</div></div>
      ${toggleHtml('swAutoGuild', '新角色自动加入指定公会', '创建角色成功后免审核直接成为目标公会成员；仅对新角色生效。', !!ss.autoGuildEnabled)}
      ${toggleHtml('swNoLeaveGuild', '禁止玩家自行退会', '开启后所有成员不能主动退会，会长或管理员仍可移除成员。', !!ss.guildLeaveDisabled)}
      <div class="field" style="margin-top:12px;max-width:260px;">
        <label class="field-label">目标自动入会公会 ID</label>
        <input id="inpAutoGuildId" type="number" min="1" value="${ss.autoGuildId}" />
      </div>
      <div class="form-row" style="justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveGuild">保存设置</button></div>
    `;
    document.getElementById('btnSaveGuild').onclick = async () => {
      cfg.serverSettings.autoGuildEnabled = document.getElementById('swAutoGuild').checked;
      cfg.serverSettings.guildLeaveDisabled = document.getElementById('swNoLeaveGuild').checked;
      cfg.serverSettings.autoGuildId = Number(document.getElementById('inpAutoGuildId').value) || 1;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 7. 疲劳设置 ====================
  if (sub === 'fatigue') {
    const ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">疲劳设置与组队经验 ${tierBadge('live', '实时热生效')}</div></div>
      <div class="info-banner">保存后立即热生效，影响每日 06:00（UTC+8）疲劳重置与新建角色初始疲劳。保留当日真实已消耗疲劳值。轮回 90 实配：普通 188 / 黑钻 328。</div>
      <div class="grid-3">
        <div class="field"><label class="field-label">普通角色每日疲劳上限（1–999）</label><input id="inpNormFt" type="number" min="1" max="999" value="${ss.normalFatigueLimit}" /></div>
        <div class="field"><label class="field-label">黑钻每日疲劳上限（1–999）</label><input id="inpBdFt" type="number" min="1" max="999" value="${ss.blackDiamondFatigueLimit}" /></div>
        <div class="field"><label class="field-label">组队击杀经验倍率（%）</label><input id="inpPartyExp" type="number" min="1" max="1000" value="${ss.partyMonsterExpPercent}" /></div>
      </div>
      <div class="form-row" style="justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveFatigue">保存疲劳设置</button></div>
    `;
    document.getElementById('btnSaveFatigue').onclick = async () => {
      cfg.serverSettings.normalFatigueLimit = Math.max(1, Math.min(999, Number(document.getElementById('inpNormFt').value) || 188));
      cfg.serverSettings.blackDiamondFatigueLimit = Math.max(1, Math.min(999, Number(document.getElementById('inpBdFt').value) || 328));
      cfg.serverSettings.partyMonsterExpPercent = Math.max(1, Math.min(1000, Number(document.getElementById('inpPartyExp').value) || 100));
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 8. 史诗掉落（含称号史诗概率加成 + 七档奖励） ====================
  if (sub === 'epic_drop') {
    const ss = cfg.serverSettings;
    const bonuses = cfg.epicTitleBonuses || [];
    const tiers = (ss.epicCeraRewards && ss.epicCeraRewards.length) ? ss.epicCeraRewards.join(',') : '50,55,60,65,70,75,80';
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">史诗掉落 · 七档返利 · 称号概率加成 ${tierBadge('live', '实时热生效')}</div></div>
      <div class="grid-3">
        <div class="field"><label class="field-label">深渊装备数量倍率（%）</label><input id="inpHellPct" type="number" min="0" max="1000" value="${ss.hellEquipmentCountPercent}" /></div>
        <div class="field"><label class="field-label">深渊史诗奖励币种</label>
          <select id="selEpicCur">
            <option value="cera" ${ss.epicRewardCurrency === 'cera' ? 'selected' : ''}>点券 (cera)</option>
            <option value="token_cera" ${ss.epicRewardCurrency !== 'cera' ? 'selected' : ''}>代币券 (token_cera)</option>
          </select>
        </div>
        <div class="field"><label class="field-label">七档史诗奖励（逗号分隔，0 不发奖）</label><input id="inpEpicTiers" type="text" class="mono" value="${gm.esc(tiers)}" /></div>
      </div>
      ${toggleHtml('swEpicCera', '开启深渊史诗奖励', '按本次掉落归属角色的史诗装备件数，自动向账号钱包发放对应档位点券/代币券。', !!ss.epicCeraRewardEnabled)}
      ${toggleHtml('swEpicAnn', '开启深渊史诗掉落全服公告', '玩家拾取史诗装备时全服播报并同步深渊排行榜。', !!ss.epicAnnouncement)}

      <div class="card-head" style="margin-top:16px;">
        <div class="card-title">称号史诗概率加成 <span class="card-hint">仅佩戴在称号栏且未过期时生效，多组不叠加</span></div>
        <button class="btn btn-sm" id="btnAddTitleBonus">+ 添加称号加成</button>
      </div>
      <div class="table-wrap" style="max-height:190px;margin-bottom:12px;">
        <table>
          <thead><tr><th>称号物品</th><th>ID</th><th style="width:140px;">史诗相对加成 (%)</th><th style="width:70px;">操作</th></tr></thead>
          <tbody>
            ${bonuses.length === 0 ? `<tr><td colspan="4" style="text-align:center;color:var(--text-3);padding:16px;">暂无称号加成配置</td></tr>` :
              bonuses.map((b, i) => `
                <tr>
                  <td><strong>${gm.esc(b.name || '称号 #' + (b.itemId || b.titleId))}</strong></td>
                  <td class="mono">${b.itemId || b.titleId}</td>
                  <td><input type="number" min="0" max="1000" value="${b.bonusPercent ?? 10}" data-tb-pct="${i}" /></td>
                  <td><button class="btn btn-xs btn-danger" data-tb-rm="${i}">移除</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
      <div class="form-row" style="justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveEpic">保存史诗掉落配置</button></div>
    `;
    pane.querySelectorAll('[data-tb-pct]').forEach(inp => { inp.onchange = () => { bonuses[Number(inp.dataset.tbPct)].bonusPercent = Math.max(0, Number(inp.value) || 0); }; });
    pane.querySelectorAll('[data-tb-rm]').forEach(b => { b.onclick = () => { bonuses.splice(Number(b.dataset.tbRm), 1); renderSingleSettingsPanel(pane, sub, stab, gm); }; });
    document.getElementById('btnAddTitleBonus').onclick = () => {
      gm.openItemPickerModal(item => {
        bonuses.push({ itemId: item.id, titleId: item.id, name: item.name, bonusPercent: 15 });
        cfg.epicTitleBonuses = bonuses;
        renderSingleSettingsPanel(pane, sub, stab, gm);
      });
    };
    document.getElementById('btnSaveEpic').onclick = async () => {
      const arr = document.getElementById('inpEpicTiers').value.split(',').map(x => Number(x.trim())).filter(n => !isNaN(n) && n >= 0);
      cfg.serverSettings.hellEquipmentCountPercent = Number(document.getElementById('inpHellPct').value) || 150;
      cfg.serverSettings.epicRewardCurrency = document.getElementById('selEpicCur').value;
      cfg.serverSettings.epicCeraRewards = arr.length ? arr : [50, 55, 60, 65, 70, 75, 80];
      cfg.serverSettings.epicCeraRewardEnabled = document.getElementById('swEpicCera').checked;
      cfg.serverSettings.epicAnnouncement = document.getElementById('swEpicAnn').checked;
      cfg.epicTitleBonuses = bonuses;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 9. 公告播报（6 个子页签全齐！） ====================
  if (sub === 'broadcast') {
    if (stab === 'announce') {
      pane.innerHTML = `
        <div class="card-head"><div class="card-title">即时全服公告 ${tierBadge('live', '实时推送')}</div></div>
        <div class="info-banner">点击发送后立即向全服在线玩家广播（1–200 字），支持一键填入默认停服更新提醒。</div>
        <div class="field">
          <label class="field-label">公告内容</label>
          <textarea id="inpBcastMsg" rows="3" maxlength="200" placeholder="输入即时全服公告内容…"></textarea>
        </div>
        <div class="form-row" style="justify-content:space-between;">
          <button class="btn btn-sm" id="btnBcastPreset">填入默认 5 分钟更新提醒</button>
          <button class="btn btn-primary" id="btnSendBcast">立即全服广播</button>
        </div>
      `;
      document.getElementById('btnBcastPreset').onclick = () => {
        document.getElementById('inpBcastMsg').value = '服务器即将在五分钟后更新，请合理安排时间。';
      };
      document.getElementById('btnSendBcast').onclick = async () => {
        const msg = document.getElementById('inpBcastMsg').value.trim();
        if (!msg) return gm.toast('请填写公告内容', false);
        const r = await gm.api('/api/admin/gm/broadcast', { method: 'POST', body: JSON.stringify({ target: 'all', message: msg, confirm: true }) });
        if (r?.ok) { gm.toast('全服公告已发送', true); gm.logOp('即时全服公告: ' + msg); document.getElementById('inpBcastMsg').value = ''; }
        else gm.toast('发送失败: ' + (r?.error || '未知错误'), false);
      };
      return;
    }

    if (stab === 'native') {
      const ss = cfg.serverSettings;
      pane.innerHTML = `
        <div class="card-head"><div class="card-title">游戏内播报开关 ${tierBadge('live', '实时热生效')}</div></div>
        ${toggleHtml('swAnnClear', '开启副本通关播报', '默认开启；成功通关团本/高难副本后向在线玩家播报，组队合并为一条。', !!ss.clearAnnouncement)}
        ${toggleHtml('swAnnInc', '开启未通关播报', '主动退出或失败离场时只播报本人，掉线不播报。', !!ss.incompleteAnnouncement)}
        ${toggleHtml('swAnnInf', '开启无限深渊播报', '每轮循环回到起始房间并加载完成后播报一次。', !!ss.infiniteAbyssAnnouncement)}
        <div class="form-row" style="justify-content:flex-end;margin-top:12px;"><button class="btn btn-primary" id="btnSaveAnnSw">保存播报开关</button></div>
      `;
      document.getElementById('btnSaveAnnSw').onclick = async () => {
        cfg.serverSettings.clearAnnouncement = document.getElementById('swAnnClear').checked;
        cfg.serverSettings.incompleteAnnouncement = document.getElementById('swAnnInc').checked;
        cfg.serverSettings.infiniteAbyssAnnouncement = document.getElementById('swAnnInf').checked;
        await saveOpsRules(gm, cfg);
      };
      return;
    }

    if (stab === 'cdk-announcement') {
      const env = await loadDomain(gm, 'cdk-announcement');
      const c = env?.content || { enabled: true, template: '【福利播报】恭喜勇士 {character} 成功兑换【{campaign}】礼包！' };
      pane.innerHTML = `
        <div class="card-head">
          <div class="card-title">CDK 兑换全服播报 ${tierBadge('live', '实时联动')}</div>
          <span class="card-hint mono">rev ${env?.revision ?? 1}</span>
        </div>
        ${toggleHtml('swCdkAnn', '启用 CDK 兑换全服播报', '开启后，玩家成功兑换 CDK 或口令码时，自动向全服在线玩家广播下方模板。', c.enabled !== false)}
        <div class="field" style="margin-top:12px;">
          <label class="field-label">播报模板（支持占位符 <code>{character}</code> / <code>{campaign}</code> / <code>{account}</code>）</label>
          <input id="inpCdkTpl" type="text" value="${gm.esc(c.template || '')}" />
        </div>
        <div class="form-row" style="justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveCdkAnn">保存设置</button></div>
      `;
      document.getElementById('btnSaveCdkAnn').onclick = async () => {
        await saveDomain(gm, 'cdk-announcement', env?.revision, {
          enabled: document.getElementById('swCdkAnn').checked,
          template: document.getElementById('inpCdkTpl').value.trim()
        }, 'CDK 播报配置已保存');
      };
      return;
    }

    if (stab === 'notices') {
      const nRes = await gm.api('/api/admin/notices');
      const notices = nRes?.notices || [];
      pane.innerHTML = `
        <div class="card-head">
          <div class="card-title">登录器公告栏 ${tierBadge('live', '实时生效')}</div>
          <button class="btn btn-sm btn-primary" id="btnAddNotice">+ 发布公告</button>
        </div>
        <div class="table-wrap" style="max-height:360px;">
          <table>
            <thead><tr><th>标题</th><th>正文摘要</th><th style="width:65px;">置顶</th><th style="width:72px;">操作</th></tr></thead>
            <tbody>
              ${notices.length === 0 ? `<tr><td colspan="4" style="text-align:center;color:var(--text-3);padding:20px;">暂无公告</td></tr>` :
                notices.map(n => `
                  <tr>
                    <td><strong>${gm.esc(n.title)}</strong></td>
                    <td style="color:var(--text-2);">${gm.esc((n.content || '').slice(0, 80))}</td>
                    <td>${n.pinned ? '<span class="badge badge-accent">置顶</span>' : '—'}</td>
                    <td><button class="btn btn-xs btn-danger" data-del-notice="${n.id}">删除</button></td>
                  </tr>
                `).join('')}
            </tbody>
          </table>
        </div>
      `;
      document.getElementById('btnAddNotice').onclick = () => {
        gm.openModal('发布登录器公告', `
          <div class="field"><label class="field-label">公告标题</label><input id="mNotTitle" type="text" value="系统公告" /></div>
          <div class="field"><label class="field-label">公告正文</label><textarea id="mNotBody" rows="4"></textarea></div>
          <label class="form-row"><input type="checkbox" id="mNotPin" checked /> 置顶显示</label>
        `, async () => {
          const r = await gm.api('/api/admin/notices', {
            method: 'POST',
            body: JSON.stringify({ title: document.getElementById('mNotTitle').value.trim(), content: document.getElementById('mNotBody').value.trim(), category: 'notice', pinned: document.getElementById('mNotPin').checked })
          });
          if (r?.ok) { gm.closeModal(); gm.toast('公告已发布', true); renderSingleSettingsPanel(pane, sub, stab, gm); }
        }, '确认发布');
      };
      pane.querySelectorAll('[data-del-notice]').forEach(b => {
        b.onclick = async () => { await gm.api('/api/admin/notices/' + b.dataset.delNotice, { method: 'DELETE' }); renderSingleSettingsPanel(pane, sub, stab, gm); };
      });
      return;
    }

    if (stab === 'launcher-links') {
      const env = await loadDomain(gm, 'launcher-links');
      const c = env?.content || {};
      pane.innerHTML = `
        <div class="card-head">
          <div class="card-title">登录器联系入口 ${tierBadge('live', '同步 /api/public/server-info')}</div>
          <span class="card-hint mono">rev ${env?.revision ?? 1}</span>
        </div>
        <div class="grid-2">
          <div class="field"><label class="field-label">玩家交流 QQ 群号</label><input id="llQq" type="text" value="${gm.esc(c.qqGroup || '')}" placeholder="如 123456789" /></div>
          <div class="field"><label class="field-label">一键加群链接</label><input id="llQqUrl" type="text" value="${gm.esc(c.qqGroupUrl || '')}" placeholder="https://qm.qq.com/..." /></div>
          <div class="field"><label class="field-label">客服 / 工单入口链接</label><input id="llSup" type="text" value="${gm.esc(c.supportUrl || '')}" placeholder="https://..." /></div>
          <div class="field"><label class="field-label">官方网站 / 资料站链接</label><input id="llWeb" type="text" value="${gm.esc(c.websiteUrl || '')}" placeholder="https://..." /></div>
        </div>
        <div class="field"><label class="field-label">充值指引链接</label><input id="llPay" type="text" value="${gm.esc(c.rechargeGuideUrl || '')}" placeholder="https://..." /></div>
        <div class="form-row" style="justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveLL">保存联系入口</button></div>
      `;
      document.getElementById('btnSaveLL').onclick = async () => {
        await saveDomain(gm, 'launcher-links', env?.revision, {
          qqGroup: document.getElementById('llQq').value.trim(),
          qqGroupUrl: document.getElementById('llQqUrl').value.trim(),
          supportUrl: document.getElementById('llSup').value.trim(),
          websiteUrl: document.getElementById('llWeb').value.trim(),
          rechargeGuideUrl: document.getElementById('llPay').value.trim()
        }, '登录器联系入口已保存');
      };
      return;
    }

    if (stab === 'announce-schedule') {
      const env = await loadDomain(gm, 'announce-schedule');
      const items = (env?.content?.items || []).map(x => ({ ...x }));
      const redraw = () => {
        pane.innerHTML = `
          <div class="card-head">
            <div class="card-title">定时公告（最多 100 条） ${tierBadge('sched', '后台真实定时播报')}</div>
            <button class="btn btn-sm btn-primary" id="btnAddSchAnn">+ 新增定时公告</button>
          </div>
          <div class="info-banner">由服务端后台常驻调度器按北京时间每 30 秒巡检，到达间隔分钟且处于有效时段内即通过 <code>DfoServer</code> 全服广播。</div>
          <div class="table-wrap" style="max-height:340px;">
            <table>
              <thead><tr><th style="width:130px;">标题</th><th>广播内容（≤200 字）</th><th style="width:80px;">间隔(分)</th><th style="width:135px;">生效时段</th><th style="width:55px;">启用</th><th style="width:65px;">操作</th></tr></thead>
              <tbody>
                ${items.length === 0 ? `<tr><td colspan="6" style="text-align:center;color:var(--text-3);padding:20px;">暂无定时公告</td></tr>` :
                  items.map((it, i) => `
                    <tr>
                      <td><input type="text" value="${gm.esc(it.title || '')}" data-sa-f="${i}:title" /></td>
                      <td><input type="text" value="${gm.esc(it.content || '')}" data-sa-f="${i}:content" /></td>
                      <td><input type="number" min="1" max="1440" value="${it.intervalMinutes ?? 30}" data-sa-n="${i}:intervalMinutes" /></td>
                      <td><div class="form-row" style="flex-wrap:nowrap;gap:3px;"><input type="time" value="${gm.esc(it.from || '00:00')}" data-sa-f="${i}:from" /><input type="time" value="${gm.esc(it.until || '23:59')}" data-sa-f="${i}:until" /></div></td>
                      <td><input type="checkbox" ${it.enabled !== false ? 'checked' : ''} data-sa-chk="${i}" /></td>
                      <td><button class="btn btn-xs btn-danger" data-sa-rm="${i}">删除</button></td>
                    </tr>
                  `).join('')}
              </tbody>
            </table>
          </div>
          <div class="form-row" style="justify-content:space-between;margin-top:12px;">
            <span class="card-hint mono">共 ${items.length} / 100 条 · rev ${env?.revision ?? 1}</span>
            <button class="btn btn-primary" id="btnSaveSchAnn">保存并启用调度</button>
          </div>
        `;
        pane.querySelectorAll('[data-sa-f]').forEach(inp => { inp.onchange = () => { const [i, f] = inp.dataset.saF.split(':'); items[Number(i)][f] = inp.value; }; });
        pane.querySelectorAll('[data-sa-n]').forEach(inp => { inp.onchange = () => { const [i, f] = inp.dataset.saN.split(':'); items[Number(i)][f] = Math.max(1, Number(inp.value) || 30); }; });
        pane.querySelectorAll('[data-sa-chk]').forEach(chk => { chk.onchange = () => { items[Number(chk.dataset.saChk)].enabled = chk.checked; }; });
        pane.querySelectorAll('[data-sa-rm]').forEach(b => { b.onclick = () => { items.splice(Number(b.dataset.saRm), 1); redraw(); }; });
        document.getElementById('btnAddSchAnn').onclick = () => {
          if (items.length >= 100) return gm.toast('定时公告最多 100 条', false);
          items.push({ id: 'sa_' + Date.now(), title: '日常提醒', content: '欢迎来到轮回 95 融合服！输入 /帮助 查看可用福利指令。', intervalMinutes: 30, from: '00:00', until: '23:59', enabled: true });
          redraw();
        };
        document.getElementById('btnSaveSchAnn').onclick = async () => {
          for (let i = 0; i < items.length; i++) {
            if (!(items[i].title || '').trim()) return gm.toast(`第 ${i + 1} 项标题不能为空`, false);
            if (!(items[i].content || '').trim()) return gm.toast(`第 ${i + 1} 项内容不能为空`, false);
          }
          const saved = await saveDomain(gm, 'announce-schedule', env?.revision, { items }, '定时公告已保存');
          if (saved) renderSingleSettingsPanel(pane, sub, stab, gm);
        };
      };
      redraw();
      return;
    }
  }

  // ==================== 10. 战力排行榜（总开关 + 公式 + 榜单 + 禁榜/解禁） ====================
  if (sub === 'power_rank') {
    const [cfgEnv, rankRes] = await Promise.all([loadDomain(gm, 'combat-ranking-config'), gm.api('/api/admin/power-ranking?limit=100')]);
    const c = cfgEnv?.content || { enabled: true, refreshIntervalMinutes: 5, fullRefreshTime: '06:00', formula: {}, bannedCharacters: [] };
    const bannedSet = new Set(c.bannedCharacters || []);
    const rows = rankRes?.data || [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">战力排行榜管理 ${tierBadge('live', '实时统计')}</div>
        <button class="btn btn-sm" id="btnRefPow">刷新榜单快照</button>
      </div>
      ${toggleHtml('swPowEn', '启用战力排行榜', '每天北京时间 06:00 全量刷新；关闭总开关后停止对外展示，保留历史战力。', c.enabled !== false)}
      <div class="grid-4" style="margin-top:10px;">
        <div class="field"><label class="field-label">强化权重</label><input id="pfReinf" type="number" value="${c.formula?.reinforceWeight ?? 120}" /></div>
        <div class="field"><label class="field-label">增幅权重</label><input id="pfAmp" type="number" value="${c.formula?.amplifyWeight ?? 180}" /></div>
        <div class="field"><label class="field-label">锻造权重</label><input id="pfRef" type="number" value="${c.formula?.refineWeight ?? 150}" /></div>
        <div class="field"><label class="field-label">史诗单件加分</label><input id="pfEpic" type="number" value="${c.formula?.epicBonus ?? 300}" /></div>
      </div>
      <div class="form-row" style="justify-content:space-between;margin-bottom:14px;">
        <span class="card-hint">游戏内输入 <code>/战力榜</code> 查看 Top10，输入 <code>#战力</code> 计算个人战力。已禁榜 ${bannedSet.size} 人。</span>
        <button class="btn btn-primary btn-sm" id="btnSavePowCfg">保存总开关与公式</button>
      </div>
      <div class="table-wrap" style="max-height:320px;">
        <table>
          <thead><tr><th>排名</th><th>角色名</th><th>账号</th><th>职业</th><th>等级</th><th>战力</th><th>状态</th><th style="width:95px;">禁榜控制</th></tr></thead>
          <tbody>
            ${rows.length === 0 ? `<tr><td colspan="8" style="text-align:center;color:var(--text-3);padding:20px;">暂无角色战力数据</td></tr>` :
              rows.map(x => {
                const isB = x.bannedFromRank || bannedSet.has(x.characterName);
                return `
                  <tr>
                    <td class="mono">#${x.rank}</td>
                    <td><strong>${gm.esc(x.characterName)}</strong> ${isB ? '<span class="badge badge-danger">已禁榜</span>' : ''}</td>
                    <td class="mono">${gm.esc(x.account)}</td>
                    <td>${gm.esc(x.profession)}</td>
                    <td class="mono">Lv.${x.level}</td>
                    <td class="mono" style="color:var(--accent-hover);font-weight:600;">${Number(x.power).toLocaleString()}</td>
                    <td><span class="badge ${x.online ? 'badge-live' : 'badge-muted'}">${x.online ? '在线' : '离线'}</span></td>
                    <td><button class="btn btn-xs ${isB ? '' : 'btn-danger'}" data-pow-ban="${gm.esc(x.characterName)}" data-isb="${isB ? '1' : '0'}">${isB ? '解除禁榜' : '禁止上榜'}</button></td>
                  </tr>
                `;
              }).join('')}
          </tbody>
        </table>
      </div>
    `;
    document.getElementById('btnRefPow').onclick = () => renderSingleSettingsPanel(pane, sub, stab, gm);
    const persistPow = async (nextBanned) => {
      const next = {
        ...c,
        enabled: document.getElementById('swPowEn').checked,
        formula: {
          reinforceWeight: Number(document.getElementById('pfReinf').value) || 120,
          amplifyWeight: Number(document.getElementById('pfAmp').value) || 180,
          refineWeight: Number(document.getElementById('pfRef').value) || 150,
          levelWeight: c.formula?.levelWeight ?? 20,
          epicBonus: Number(document.getElementById('pfEpic').value) || 300
        },
        bannedCharacters: Array.from(nextBanned)
      };
      if (await saveDomain(gm, 'combat-ranking-config', cfgEnv?.revision, next, '战力榜配置已保存')) {
        renderSingleSettingsPanel(pane, sub, stab, gm);
      }
    };
    document.getElementById('btnSavePowCfg').onclick = () => persistPow(bannedSet);
    pane.querySelectorAll('[data-pow-ban]').forEach(b => {
      b.onclick = () => {
        const ch = b.dataset.powBan;
        if (b.dataset.isb === '1') bannedSet.delete(ch); else bannedSet.add(ch);
        persistPow(bannedSet);
      };
    });
    return;
  }

  // ==================== 11. 深渊排行榜（配置 + 周期 + 三榜） ====================
  if (sub === 'abyss_rank') {
    const wk = gm.state.abyssWeek || '';
    const [cfgEnv, r] = await Promise.all([
      loadDomain(gm, 'abyss-ranking-config'),
      gm.api('/api/public/abyss-ranking' + (wk ? '?week=' + encodeURIComponent(wk) : ''))
    ]);
    const c = cfgEnv?.content || { enabled: true, boardName: '深渊史诗榜', minRunsToQualify: 50, resetRule: '每周一 00:00（UTC+8）结算' };
    const weeks = r?.weeks || [];
    const subBoard = gm.state.abyssBoard || 'raw';
    const list = subBoard === 'grind' ? (r?.grindBoard || []) : subBoard === 'lucky' ? (r?.luckyBoard || []) : subBoard === 'unlucky' ? (r?.unluckyBoard || []) : (r?.rows || []);
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">深渊排行榜配置与榜单 ${tierBadge('live', '实时同步')}</div>
        <div class="form-row">
          <select id="selAbyssWk" style="width:130px;">${weeks.map(w => `<option value="${gm.esc(w)}" ${w === r?.week ? 'selected' : ''}>${gm.esc(w)}</option>`).join('')}</select>
          <button class="btn btn-sm" id="btnRefAbyss">刷新</button>
        </div>
      </div>
      <div class="grid-3">
        <div class="field"><label class="field-label">榜单名称（1–12 字）</label><input id="abName" type="text" maxlength="12" value="${gm.esc(c.boardName || '深渊史诗榜')}" /></div>
        <div class="field"><label class="field-label">上榜最低深渊次数</label><input id="abMin" type="number" min="1" value="${c.minRunsToQualify ?? 50}" /></div>
        <div class="field" style="display:flex;align-items:flex-end;gap:10px;">
          <label class="form-row"><input type="checkbox" id="abEn" ${c.enabled !== false ? 'checked' : ''} /> 启用深渊排行榜</label>
          <button class="btn btn-primary btn-sm" id="btnSaveAbCfg" style="margin-left:auto;">保存配置</button>
        </div>
      </div>
      <div class="tab-strip" style="margin-top:4px;">
        <button class="tab-btn ${subBoard === 'raw' ? 'active' : ''}" data-ab="raw">综合史诗榜</button>
        <button class="tab-btn ${subBoard === 'grind' ? 'active' : ''}" data-ab="grind">肝帝榜</button>
        <button class="tab-btn ${subBoard === 'lucky' ? 'active' : ''}" data-ab="lucky">欧皇榜</button>
        <button class="tab-btn ${subBoard === 'unlucky' ? 'active' : ''}" data-ab="unlucky">非酋榜</button>
      </div>
      <div class="table-wrap" style="max-height:310px;">
        <table>
          <thead><tr><th>排名</th><th>角色名</th><th>账号</th><th>深渊次数</th><th>史诗件数</th><th>平均出货</th><th>累计返点券</th><th>最近出货</th></tr></thead>
          <tbody>
            ${list.length === 0 ? `<tr><td colspan="8" style="text-align:center;color:var(--text-3);padding:20px;">本周期暂无深渊史诗出货记录</td></tr>` :
              list.map(x => `
                <tr>
                  <td class="mono">#${x.rank}</td>
                  <td><strong>${gm.esc(x.characterName)}</strong></td>
                  <td class="mono">${gm.esc(x.account || x.accountMasked || '—')}</td>
                  <td class="mono">${x.runs ?? 0}</td>
                  <td class="mono" style="color:var(--amber);font-weight:600;">${x.epics} 件</td>
                  <td class="mono">${Number(x.averageDrop || 0).toFixed(3)}</td>
                  <td class="mono" style="color:var(--emerald);">${Number(x.ceraRewarded || 0).toLocaleString()}</td>
                  <td>${gm.esc(x.lastItemName || '—')}</td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    `;
    document.getElementById('selAbyssWk').onchange = e => { gm.state.abyssWeek = e.target.value; renderSingleSettingsPanel(pane, sub, stab, gm); };
    document.getElementById('btnRefAbyss').onclick = () => renderSingleSettingsPanel(pane, sub, stab, gm);
    pane.querySelectorAll('[data-ab]').forEach(b => { b.onclick = () => { gm.state.abyssBoard = b.dataset.ab; renderSingleSettingsPanel(pane, sub, stab, gm); }; });
    document.getElementById('btnSaveAbCfg').onclick = async () => {
      const name = document.getElementById('abName').value.trim();
      if (!name || name.length > 12) return gm.toast('榜名须为 1–12 字', false);
      await saveDomain(gm, 'abyss-ranking-config', cfgEnv?.revision, {
        ...c,
        enabled: document.getElementById('abEn').checked,
        boardName: name,
        minRunsToQualify: Math.max(1, Number(document.getElementById('abMin').value) || 50)
      }, '深渊排行榜配置已保存');
    };
    return;
  }

  // ==================== 12. 客户端与频道 ====================
  if (sub === 'client_channel') {
    if (stab === 'channel-policy') {
      const env = await loadDomain(gm, 'channel-policy');
      const channels = (env?.content?.channels || []).map(x => ({ ...x }));
      pane.innerHTML = `
        <div class="card-head">
          <div class="card-title">游戏频道策略管理 ${tierBadge('hook', '已持久化·频道白名单')}</div>
          <span class="card-hint mono">rev ${env?.revision ?? 1}</span>
        </div>
        <div class="info-banner">按游戏“频道选择”中的大频道管理（普通区域 / 团队频道 / 特殊区域 / 决斗场），每个开启的大频道独立分线。</div>
        <div class="table-wrap" style="max-height:360px;">
          <table>
            <thead><tr><th style="width:80px;">频道 ID</th><th>大频道名称</th><th style="width:110px;">分区类别</th><th style="width:90px;">状态</th></tr></thead>
            <tbody>
              ${channels.map((ch, i) => `
                <tr>
                  <td class="mono">#${ch.id}</td>
                  <td><strong>${gm.esc(ch.name)}</strong></td>
                  <td><span class="badge badge-muted">${gm.esc(ch.category)}</span></td>
                  <td><label class="switch"><input type="checkbox" ${ch.enabled ? 'checked' : ''} data-ch-i="${i}" /><span class="slider"></span></label></td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
        <div class="form-row" style="justify-content:flex-end;margin-top:12px;"><button class="btn btn-primary" id="btnSaveChPol">保存频道策略</button></div>
      `;
      pane.querySelectorAll('[data-ch-i]').forEach(chk => { chk.onchange = () => { channels[Number(chk.dataset.chI)].enabled = chk.checked; }; });
      document.getElementById('btnSaveChPol').onclick = async () => {
        if (await saveDomain(gm, 'channel-policy', env?.revision, { channels }, '频道策略已保存'))
          renderSingleSettingsPanel(pane, sub, stab, gm);
      };
      return;
    }

    // server-name & process control
    const [ov, disp, upd, bk, logs] = await Promise.all([
      gm.api('/api/admin/overview'),
      gm.api('/api/admin/display-mode'),
      gm.api('/api/admin/updates'),
      gm.api('/api/admin/backups'),
      gm.api('/api/admin/logs?limit=120')
    ]);
    const st = ov?.gameStatus;
    const mode = disp?.mode || 'wide';
    const files = upd?.manifest?.files || [];
    const backups = bk?.backups || [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">服务器名称与进程控制 ${tierBadge('live', '实时控制')}</div>
        <div class="form-row">
          <button class="btn btn-sm btn-success" id="btnSrvStart">启动服务端</button>
          <button class="btn btn-sm btn-danger" id="btnSrvStop">优雅停服</button>
          <button class="btn btn-sm btn-primary" id="btnSrvRestart">重启服务端</button>
        </div>
      </div>
      <div class="card card-alt compact">
        <div class="form-row" style="justify-content:space-between;">
          <div class="field" style="flex:1;max-width:340px;margin:0;">
            <label class="field-label">服务器名称（最多 32 字，同步登录器与游戏标题）</label>
            <input id="inpSrvName" type="text" maxlength="32" value="${gm.esc(ov?.serverName || '轮回 95融合服')}" />
          </div>
          <button class="btn btn-primary btn-sm" id="btnSaveSrvName">保存服务器名称</button>
        </div>
      </div>
      <div class="kpi-strip">
        <div class="kpi-card"><div class="kpi-label">游戏进程状态</div><div class="kpi-val ${ov?.gameReachable ? 'emerald' : ''}" style="font-size:15px;">${ov?.gameReachable ? '运行中 PID ' + (st?.pid ?? '') : '已停止'}</div></div>
        <div class="kpi-card"><div class="kpi-label">当前在线</div><div class="kpi-val accent">${st?.online ?? 0}</div></div>
        <div class="kpi-card"><div class="kpi-label">显示几何</div><div class="kpi-val" style="font-size:14px;">${mode === 'wide' ? '16:9 宽屏' : '4:3 原生'}</div></div>
        <div class="kpi-card"><div class="kpi-label">热更新文件</div><div class="kpi-val">${files.length}</div></div>
      </div>
      <div class="grid-2">
        <div class="card card-alt compact">
          <div class="card-title" style="margin-bottom:8px;">显示模式 & 热更新清单</div>
          <div class="form-row">
            <button class="btn btn-sm ${mode === 'wide' ? 'btn-primary' : ''}" id="btnModeWide">16:9 宽屏 (wide)</button>
            <button class="btn btn-sm ${mode === 'native' ? 'btn-primary' : ''}" id="btnModeNative">4:3 原生 (native)</button>
            <button class="btn btn-sm" id="btnRefreshUpd">刷新更新清单</button>
          </div>
        </div>
        <div class="card card-alt compact">
          <div class="card-title" style="margin-bottom:8px;">数据库热备 & 管理员安全</div>
          <div class="form-row">
            <button class="btn btn-sm btn-primary" id="btnBackupNow">立即热备 (${backups.length} 份)</button>
            <button class="btn btn-sm" id="btnChgAdminPwd">修改管理员密码</button>
          </div>
        </div>
      </div>
      <div class="card-title" style="margin:8px 0 6px;">DfoServer 实时控制台输出</div>
      <div class="log-viewer">${gm.esc((logs?.lines || []).join('\n') || '暂无日志')}</div>
    `;
    document.getElementById('btnSaveSrvName').onclick = async () => {
      const r = await gm.api('/api/admin/gm-ext/server-name', { method: 'POST', body: JSON.stringify({ serverName: document.getElementById('inpSrvName').value.trim() }) });
      if (r?.ok) { gm.toast(r.message, true); document.getElementById('sbServerName').textContent = r.serverName; }
      else gm.toast(r?.error || '保存失败', false);
    };
    const act = async a => {
      const res = await gm.api('/api/admin/process/' + a, { method: 'POST' });
      gm.toast(res?.message || (res?.ok ? '操作成功' : '操作失败'), !!res?.ok);
      setTimeout(() => renderSingleSettingsPanel(pane, sub, stab, gm), 1400);
    };
    document.getElementById('btnSrvStart').onclick = () => act('start');
    document.getElementById('btnSrvStop').onclick = () => { if (confirm('确认优雅停止 DfoServer？')) act('stop'); };
    document.getElementById('btnSrvRestart').onclick = () => { if (confirm('确认重启 DfoServer？')) act('restart'); };
    const swMode = async m => {
      const res = await gm.api('/api/admin/display-mode', { method: 'POST', body: JSON.stringify({ mode: m }) });
      gm.toast(res?.message || '切换完成', !!res?.ok);
      renderSingleSettingsPanel(pane, sub, stab, gm);
    };
    document.getElementById('btnModeWide').onclick = () => swMode('wide');
    document.getElementById('btnModeNative').onclick = () => swMode('native');
    document.getElementById('btnRefreshUpd').onclick = async () => {
      const res = await gm.api('/api/admin/updates/refresh', { method: 'POST' });
      gm.toast(res?.ok ? `清单已刷新，共 ${res.manifest.files.length} 个文件` : '刷新失败', !!res?.ok);
      renderSingleSettingsPanel(pane, sub, stab, gm);
    };
    document.getElementById('btnBackupNow').onclick = async () => {
      const res = await gm.api('/api/admin/backups/now', { method: 'POST' });
      gm.toast(res?.message || '热备完成', !!res?.ok);
      renderSingleSettingsPanel(pane, sub, stab, gm);
    };
    document.getElementById('btnChgAdminPwd').onclick = () => {
      gm.openModal('修改管理员密码', `
        <div class="field"><label class="field-label">当前密码</label><input id="mOldPwd" type="password" /></div>
        <div class="field"><label class="field-label">新密码（至少 6 位）</label><input id="mNewPwd" type="password" /></div>
      `, async () => {
        const res = await gm.api('/api/admin/password', { method: 'POST', body: JSON.stringify({ oldPassword: document.getElementById('mOldPwd').value, newPassword: document.getElementById('mNewPwd').value }) });
        if (res?.ok) { gm.closeModal(); gm.toast('管理员密码修改成功', true); }
        else gm.toast(res?.error || '修改失败', false);
      }, '确认修改');
    };
    return;
  }

  // ==================== 13. 团本规则（含开放星期 + 重置时间 + 攻坚时限 + 权重） ====================
  if (sub === 'raid_rules') {
    const rr = cfg.raidRules;
    const fmtW = arr => (arr || []).map(x => `${x.value}:${x.weight}`).join(', ');
    const parseW = str => str.split(',').map(s => s.trim().split(':')).filter(p => p.length === 2).map(p => ({ value: Number(p[0]), weight: Number(p[1]) })).filter(x => x.value >= 0 && x.weight > 0);
    const rules = (rr.rules && rr.rules.length ? rr.rules : [
      { id: 'anton', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 30, accountDailyLimit: 10 },
      { id: 'luke', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 20, accountDailyLimit: 10 },
      { id: 'fiendwar', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 20, accountDailyLimit: 10 },
      { id: 'prey', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 20, accountDailyLimit: 10 }
    ]).map(r => ({ ...r, openDays: Array.isArray(r.openDays) ? [...r.openDays] : [1,2,3,4,5,6,0] }));
    const WD = [[1,'一'],[2,'二'],[3,'三'],[4,'四'],[5,'五'],[6,'六'],[0,'日']];
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">团本规则与二阶段代币券发奖 ${tierBadge('live', '实时热生效')}</div></div>
      ${toggleHtml('swRaidP2', '启用团本二阶段通关额外发奖', '攻坚队二阶段通关时自动按下方权重随机发放代币券礼盒（默认 840266003）。', !!rr.phase2BonusEnabled)}
      <div class="grid-3" style="margin-top:10px;">
        <div class="field"><label class="field-label">次数扣减模式</label>
          <select id="selRaidMode"><option value="entry" ${rr.countMode === 'entry' ? 'selected' : ''}>入场扣减 (entry)</option><option value="clear" ${rr.countMode === 'clear' ? 'selected' : ''}>通关扣减 (clear)</option></select>
        </div>
        <div class="field"><label class="field-label">二阶段额外奖励道具 ID</label><input id="inpRaidItem" type="number" value="${rr.phase2BonusItemId}" /></div>
      </div>
      <div class="grid-2">
        <div class="field"><label class="field-label">安徒恩二阶段权重（数量:权重）</label><input id="inpWAnton" type="text" class="mono" value="${gm.esc(fmtW(rr.antonPhase2Weights))}" /></div>
        <div class="field"><label class="field-label">卢克二阶段权重</label><input id="inpWLuke" type="text" class="mono" value="${gm.esc(fmtW(rr.lukePhase2Weights))}" /></div>
        <div class="field"><label class="field-label">超时空漩涡二阶段权重</label><input id="inpWFiend" type="text" class="mono" value="${gm.esc(fmtW(rr.fiendwarPhase2Weights))}" /></div>
        <div class="field"><label class="field-label">普雷二阶段权重</label><input id="inpWPrey" type="text" class="mono" value="${gm.esc(fmtW(rr.preyPhase2Weights))}" /></div>
      </div>
      <div class="table-wrap" style="margin-top:8px;">
        <table>
          <thead><tr><th>团本</th><th>开放星期</th><th style="width:72px;">限时(分)</th><th style="width:72px;">角色周</th><th style="width:72px;">账号周</th><th style="width:72px;">账号日</th><th style="width:88px;">重置时刻</th></tr></thead>
          <tbody>
            ${rules.map((r, i) => `
              <tr>
                <td><strong>${gm.esc(r.id.toUpperCase())}</strong></td>
                <td>
                  <div class="form-row" style="gap:5px;">
                    ${WD.map(([d, lbl]) => `<label style="font-size:11px;display:inline-flex;align-items:center;gap:2px;"><input type="checkbox" data-rr-wd="${i}:${d}" ${r.openDays.includes(d) ? 'checked' : ''} />${lbl}</label>`).join('')}
                  </div>
                </td>
                <td><input type="number" min="1" max="240" value="${r.timeLimitMinutes}" data-rr="${i}:timeLimitMinutes" /></td>
                <td><input type="number" min="1" max="65535" value="${r.characterWeeklyLimit}" data-rr="${i}:characterWeeklyLimit" /></td>
                <td><input type="number" min="1" max="65535" value="${r.accountWeeklyLimit}" data-rr="${i}:accountWeeklyLimit" /></td>
                <td><input type="number" min="1" max="255" value="${r.accountDailyLimit}" data-rr="${i}:accountDailyLimit" /></td>
                <td><input type="time" value="${gm.esc(r.resetTime || '06:00')}" data-rr-s="${i}:resetTime" /></td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>
      <div class="form-row" style="justify-content:flex-end;margin-top:12px;"><button class="btn btn-primary" id="btnSaveRaid">保存并发布团本规则</button></div>
    `;
    pane.querySelectorAll('[data-rr]').forEach(inp => { inp.onchange = () => { const [i, f] = inp.dataset.rr.split(':'); rules[Number(i)][f] = Number(inp.value) || 1; }; });
    pane.querySelectorAll('[data-rr-s]').forEach(inp => { inp.onchange = () => { const [i, f] = inp.dataset.rrS.split(':'); rules[Number(i)][f] = inp.value || '06:00'; }; });
    pane.querySelectorAll('[data-rr-wd]').forEach(chk => {
      chk.onchange = () => {
        const [i, d] = chk.dataset.rrWd.split(':').map(Number);
        const set = new Set(rules[i].openDays);
        if (chk.checked) set.add(d); else set.delete(d);
        rules[i].openDays = Array.from(set);
      };
    });
    document.getElementById('btnSaveRaid').onclick = async () => {
      cfg.raidRules.countMode = document.getElementById('selRaidMode').value;
      cfg.raidRules.phase2BonusEnabled = document.getElementById('swRaidP2').checked;
      cfg.raidRules.phase2BonusItemId = Number(document.getElementById('inpRaidItem').value) || 840266003;
      cfg.raidRules.antonPhase2Weights = parseW(document.getElementById('inpWAnton').value);
      cfg.raidRules.lukePhase2Weights = parseW(document.getElementById('inpWLuke').value);
      cfg.raidRules.fiendwarPhase2Weights = parseW(document.getElementById('inpWFiend').value);
      cfg.raidRules.preyPhase2Weights = parseW(document.getElementById('inpWPrey').value);
      cfg.raidRules.rules = rules;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 14. 装备继承（含 PVF 选物 + 附魔收费 + 徽章提取） ====================
  if (sub === 'inherit') {
    const ei = cfg.equipmentInheritance, ef = cfg.enchanterFee, ex = cfg.emblemExtractor;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">装备继承 · 附魔师经验收费 · 徽章提取器 ${tierBadge('live', '实时热生效')}</div></div>
      ${toggleHtml('swInheritOn', '启用装备继承系统', '允许玩家消耗普通背包内堆叠材料进行同稀有度、等级差 <10 级的装备打造继承。', !!ei.enabled)}
      <div class="grid-2" style="margin-top:8px;">
        <div class="field">
          <label class="field-label">继承消耗材料 ID（90实配：2675334）</label>
          <div class="form-row"><input id="inpInhMat" type="number" value="${ei.materialId}" /><button class="btn btn-sm" id="btnPickInhMat">从 PVF 选择</button></div>
        </div>
        <div class="field"><label class="field-label">每次成功消耗数量</label><input id="inpInhCnt" type="number" min="1" value="${ei.materialCount}" /></div>
      </div>
      <div style="height:1px;background:var(--border);margin:12px 0;"></div>
      ${toggleHtml('swEnchFee', '启用附魔师升级经验金币收费', '附魔师每增加 1 点熟练度扣除设定金币（默认上限 1195 点，每点 28,117 金币）。', !!ef.enabled)}
      <div class="grid-2" style="margin-top:8px;">
        <div class="field"><label class="field-label">每点经验金币消耗</label><input id="inpEnchGold" type="number" value="${ef.goldPerExp}" /></div>
        <div class="field"><label class="field-label">收费经验上限</label><input id="inpEnchMax" type="number" value="${ef.maxExp}" /></div>
      </div>
      <div style="height:1px;background:var(--border);margin:12px 0;"></div>
      ${toggleHtml('swEmblemExt', '启用装扮徽章提取器（10009990）', '开启后支持在服务端无损提取时装镶嵌的徽章。', !!ex.enabled)}
      <div class="form-row" style="justify-content:flex-end;margin-top:12px;"><button class="btn btn-primary" id="btnSaveInherit">保存装备继承配置</button></div>
    `;
    document.getElementById('btnPickInhMat').onclick = () => {
      gm.openItemPickerModal(item => { document.getElementById('inpInhMat').value = item.id; gm.toast(`已选材料: ${item.name} (#${item.id})`, true); });
    };
    document.getElementById('btnSaveInherit').onclick = async () => {
      cfg.equipmentInheritance = { enabled: document.getElementById('swInheritOn').checked, materialId: Number(document.getElementById('inpInhMat').value) || 2675334, materialCount: Math.max(1, Number(document.getElementById('inpInhCnt').value) || 1) };
      cfg.enchanterFee = { enabled: document.getElementById('swEnchFee').checked, goldPerExp: Number(document.getElementById('inpEnchGold').value) || 28117, maxExp: Number(document.getElementById('inpEnchMax').value) || 1195 };
      cfg.emblemExtractor = { enabled: document.getElementById('swEmblemExt').checked, extractorItemId: ex.extractorItemId || 10009990 };
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // ==================== 15. 特权卡 ====================
  if (sub === 'privilege') {
    const pc = cfg.privilegeCard;
    pc.dailyRewards = pc.dailyRewards || [{ itemId: 2683400, quantity: 5 }, { itemId: 2682582, quantity: 30 }, { itemId: 3326, quantity: 100 }, { itemId: 15, quantity: 5 }, { itemId: 1, quantity: 10 }];
    const privListRes = await gm.api('/api/admin/privilege');
    const privAccts = privListRes?.accounts || [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">特权卡配置 ${tierBadge('live', '实时热生效')} <span class="card-hint">每日道具最多 18 种</span></div>
      </div>
      <div class="info-banner">可通过「CDK 与口令码」自动开通/续期，或在下方白名单手动开通。每日 06:00 刷新，玩家输入 <code>/特权</code> 领取每日奖励，地下城被动掉落加成由服务端实时生效。</div>
      ${toggleHtml('swPrivEnabled', '启用特权卡权益', '关闭后暂停加成与领取；有效期仍正常计时。', !!pc.enabled)}
      <div class="grid-4" style="margin-top:10px;">
        <div class="field"><label class="field-label">权益范围</label>
          <select id="selPrivScope"><option value="shared" ${pc.accountShared ? 'selected' : ''}>账号共享</option><option value="char" ${!pc.accountShared ? 'selected' : ''}>角色绑定</option></select>
        </div>
        <div class="field"><label class="field-label">金币掉落加成 (%)</label><input id="inpPrivGoldPct" type="number" min="0" max="1000" value="${pc.goldDropPercent}" /></div>
        <div class="field"><label class="field-label">深渊史诗加成 (%)</label><input id="inpPrivEpicPct" type="number" min="0" max="1000" value="${pc.hellEpicPercent}" /></div>
        <div class="field"><label class="field-label">独立掉落加成 (%)</label><input id="inpPrivIndPct" type="number" min="0" max="1000" value="${pc.independentDropPercent}" /></div>
      </div>
      <div class="grid-3">
        <div class="field"><label class="field-label">每日金币</label><input id="inpPrivDailyGold" type="number" min="0" value="${pc.dailyGold}" /></div>
        <div class="field"><label class="field-label">每日点券</label><input id="inpPrivDailyCera" type="number" min="0" value="${pc.dailyCera}" /></div>
        <div class="field"><label class="field-label">每日代币券</label><input id="inpPrivDailyTok" type="number" min="0" value="${pc.dailyTokens}" /></div>
      </div>
      <div class="card-head" style="margin-top:6px;">
        <div class="card-title">每日道具清单 (${pc.dailyRewards.length} / 18)</div>
        <button class="btn btn-sm btn-primary" id="btnAddPrivItem" ${pc.dailyRewards.length >= 18 ? 'disabled' : ''}>+ 添加道具</button>
      </div>
      <div class="table-wrap" style="margin-bottom:12px;">
        <table>
          <thead><tr><th>道具</th><th style="width:110px;">数量</th><th style="width:170px;">顺序与移除</th></tr></thead>
          <tbody>
            ${pc.dailyRewards.map((r, i) => `
              <tr>
                <td>
                  <div class="form-row">
                    <img class="item-icon" src="/api/admin/catalog/icon/${r.itemId}" onerror="this.style.visibility='hidden'" />
                    <div><strong>${gm.esc(r.name || '道具 #' + r.itemId)}</strong> <span class="item-id">#${r.itemId}</span></div>
                  </div>
                </td>
                <td><input type="number" min="1" max="99999" value="${r.quantity}" data-pr-qty="${i}" /></td>
                <td>
                  <button class="btn btn-xs" data-pr-up="${i}" ${i === 0 ? 'disabled' : ''}>上移</button>
                  <button class="btn btn-xs" data-pr-dn="${i}" ${i === pc.dailyRewards.length - 1 ? 'disabled' : ''}>下移</button>
                  <button class="btn btn-xs btn-danger" data-pr-rm="${i}">移除</button>
                </td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>
      <div class="form-row" style="justify-content:flex-end;margin-bottom:16px;"><button class="btn btn-primary" id="btnSavePrivCfg">保存特权卡配置</button></div>

      <div style="height:1px;background:var(--border);margin-bottom:12px;"></div>
      <div class="card-head">
        <div class="card-title">已开通特权卡账号白名单 (${privAccts.length})</div>
        <div class="form-row">
          <input id="inpGrantPrivAcct" type="text" placeholder="账号名" style="width:140px;" />
          <input id="inpGrantPrivDays" type="number" placeholder="天数(空=永久)" style="width:120px;" />
          <button class="btn btn-sm btn-success" id="btnGrantPrivAcct">开通 / 续期</button>
        </div>
      </div>
      <div class="table-wrap" style="max-height:190px;">
        <table>
          <thead><tr><th>账号</th><th>到期时间</th><th>来源备注</th><th style="width:72px;">操作</th></tr></thead>
          <tbody>
            ${privAccts.length === 0 ? `<tr><td colspan="4" style="text-align:center;color:var(--text-3);padding:14px;">暂无已开通账号</td></tr>` :
              privAccts.map(a => `
                <tr>
                  <td><strong>${gm.esc(a.account)}</strong></td>
                  <td class="mono">${a.expiresAt ? gm.fmtTime(a.expiresAt) : '<span class="badge badge-live">永久有效</span>'}</td>
                  <td>${gm.esc(a.note || '—')}</td>
                  <td><button class="btn btn-xs btn-danger" data-rev-priv="${gm.esc(a.account)}">撤销</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    `;
    pane.querySelectorAll('[data-pr-qty]').forEach(inp => { inp.onchange = () => { pc.dailyRewards[Number(inp.dataset.prQty)].quantity = Math.max(1, Number(inp.value) || 1); }; });
    pane.querySelectorAll('[data-pr-up]').forEach(b => { b.onclick = () => { const i = Number(b.dataset.prUp); [pc.dailyRewards[i - 1], pc.dailyRewards[i]] = [pc.dailyRewards[i], pc.dailyRewards[i - 1]]; renderSingleSettingsPanel(pane, sub, stab, gm); }; });
    pane.querySelectorAll('[data-pr-dn]').forEach(b => { b.onclick = () => { const i = Number(b.dataset.prDn); [pc.dailyRewards[i + 1], pc.dailyRewards[i]] = [pc.dailyRewards[i], pc.dailyRewards[i + 1]]; renderSingleSettingsPanel(pane, sub, stab, gm); }; });
    pane.querySelectorAll('[data-pr-rm]').forEach(b => { b.onclick = () => { pc.dailyRewards.splice(Number(b.dataset.prRm), 1); renderSingleSettingsPanel(pane, sub, stab, gm); }; });
    document.getElementById('btnAddPrivItem').onclick = () => {
      gm.openItemPickerModal(item => {
        if (pc.dailyRewards.length >= 18) return gm.toast('最多 18 种每日道具', false);
        if (pc.dailyRewards.some(x => x.itemId === item.id)) return gm.toast('该道具已在列表中，请直接修改数量', false);
        pc.dailyRewards.push({ itemId: item.id, quantity: 1, name: item.name });
        renderSingleSettingsPanel(pane, sub, stab, gm);
      });
    };
    document.getElementById('btnSavePrivCfg').onclick = async () => {
      cfg.privilegeCard = {
        enabled: document.getElementById('swPrivEnabled').checked,
        accountShared: document.getElementById('selPrivScope').value === 'shared',
        goldDropPercent: Number(document.getElementById('inpPrivGoldPct').value) || 0,
        hellEpicPercent: Number(document.getElementById('inpPrivEpicPct').value) || 0,
        independentDropPercent: Number(document.getElementById('inpPrivIndPct').value) || 0,
        dailyGold: Number(document.getElementById('inpPrivDailyGold').value) || 0,
        dailyCera: Number(document.getElementById('inpPrivDailyCera').value) || 0,
        dailyTokens: Number(document.getElementById('inpPrivDailyTok').value) || 0,
        dailyRewards: pc.dailyRewards.map(x => ({ itemId: x.itemId, quantity: x.quantity }))
      };
      await saveOpsRules(gm, cfg);
    };
    document.getElementById('btnGrantPrivAcct').onclick = async () => {
      const acct = document.getElementById('inpGrantPrivAcct').value.trim();
      const dRaw = document.getElementById('inpGrantPrivDays').value.trim();
      if (!acct) return gm.toast('请输入账号名', false);
      const r = await gm.api('/api/admin/privilege/grant', { method: 'POST', body: JSON.stringify({ account: acct, days: dRaw ? Number(dRaw) : null, note: 'GM手动开通' }) });
      if (r?.ok) { gm.toast(`已为 ${acct} 开通特权卡并同步至服务端`, true); renderSingleSettingsPanel(pane, sub, stab, gm); }
    };
    pane.querySelectorAll('[data-rev-priv]').forEach(b => {
      b.onclick = async () => {
        if (!confirm(`确认撤销 ${b.dataset.revPriv} 的特权卡？`)) return;
        await gm.api('/api/admin/privilege/revoke', { method: 'POST', body: JSON.stringify({ account: b.dataset.revPriv }) });
        gm.toast('已撤销特权卡', true);
        renderSingleSettingsPanel(pane, sub, stab, gm);
      };
    });
    return;
  }

  // ==================== 16. 幸运水果机（游戏内实时点券结算 + 爆率与流水管控） ====================
  if (sub === 'fruit_machine') {
    const ov = await gm.api('/api/admin/fruit/overview?limit=40');
    if (!ov || !ov.ok) {
      pane.innerHTML = `<div class="warn-banner">读取水果机数据失败：${gm.esc(ov?.error || '服务端不可达')}</div>`;
      return;
    }
    const fc = ov.config || {};
    const st = ov.stats || {};
    const spins = ov.recentSpins || [];
    const presetLabels = { conservative: '保守抽水 (~85%)', standard: '标准娱乐 (~93.4%)', generous: '公平爽玩 (~100%)', welfare: '活动放水 (~110%)', custom: '自定义权重' };
    pane.innerHTML = `
      <div class="card-head">
        <div>
          <div class="card-title">幸运水果机 · 游戏内点券娱乐配置 <span class="badge live">实时热生效</span></div>
          <div class="card-hint">玩家在游戏边缘点击悬浮「水果机」图标即可居中弹出；所有押注扣点券与返奖均由服务端原子校验与实时结算。</div>
        </div>
        <span class="card-hint mono">rev ${ov.revision} · 理论返奖率 <strong style="color:var(--emerald);">${ov.theoreticalRtp}%</strong></span>
      </div>

      <div class="kpi-strip" style="margin-bottom:14px;">
        <div class="kpi-card"><div class="kpi-label">今日局数 / 总局数</div><div class="kpi-val">${st.todaySpins || 0} <span style="font-size:12px;color:var(--muted);">/ ${st.totalSpins || 0}</span></div></div>
        <div class="kpi-card"><div class="kpi-label">今日押注 / 返分(积分)</div><div class="kpi-val">${(st.todayBetPoints || 0).toLocaleString()} <span style="font-size:12px;color:var(--muted);">/ ${(st.todayWinPoints || 0).toLocaleString()}</span></div></div>
        <div class="kpi-card"><div class="kpi-label">今日净回收(点券)</div><div class="kpi-val" style="color:${(st.todayCeraNet || 0) >= 0 ? 'var(--emerald)' : 'var(--rose)'};">${(st.todayCeraNet || 0) >= 0 ? '+' : ''}${(st.todayCeraNet || 0).toLocaleString()}</div></div>
        <div class="kpi-card"><div class="kpi-label">累计净回收(点券)</div><div class="kpi-val" style="color:${(st.totalCeraNet || 0) >= 0 ? 'var(--emerald)' : 'var(--rose)'};">${(st.totalCeraNet || 0) >= 0 ? '+' : ''}${(st.totalCeraNet || 0).toLocaleString()}</div></div>
      </div>

      <div class="setting-row">
        <div class="setting-info"><div class="setting-title">开放游戏内幸运水果机</div><div class="setting-desc">关闭后玩家端悬浮入口自动隐藏且服务端拒绝押注。</div></div>
        <label class="switch"><input id="swFruitEnabled" type="checkbox" ${fc.enabled !== false ? 'checked' : ''} /><span class="slider"></span></label>
      </div>
      <div class="setting-row">
        <div class="setting-info"><div class="setting-title">大奖全服世界频道播报</div><div class="setting-desc">玩家命中高倍图标或幸运追奖大奖时，自动通过世界公告播报并写入水果机底部大奖跑马灯。</div></div>
        <label class="switch"><input id="swFruitBroadcast" type="checkbox" ${fc.broadcastToGame !== false ? 'checked' : ''} /><span class="slider"></span></label>
      </div>

      <div class="grid-3" style="margin-top:12px;">
        <div class="field"><label class="field-label">兑换比例（1 积分 = N 点券）</label><input id="inpFruitRate" type="number" min="1" max="1000000" value="${fc.ceraPerPoint ?? 100}" /></div>
        <div class="field"><label class="field-label">单账号每日次数上限（0=不限）</label><input id="inpFruitLimit" type="number" min="0" max="100000" value="${fc.dailyLimit ?? 0}" /></div>
        <div class="field"><label class="field-label">爆率 / 返奖率预设</label>
          <select id="selFruitPreset">
            ${Object.entries(presetLabels).map(([k, lbl]) => `<option value="${k}" ${(fc.preset || 'standard') === k ? 'selected' : ''}>${lbl}</option>`).join('')}
          </select>
        </div>
        <div class="field"><label class="field-label">单图标押注上限（积分）</label><input id="inpFruitMaxSym" type="number" min="1" max="9999" value="${fc.maxBetPerSymbol ?? 99}" /></div>
        <div class="field"><label class="field-label">单局总押注上限（积分）</label><input id="inpFruitMaxTot" type="number" min="1" max="50000" value="${fc.maxTotalBet ?? 500}" /></div>
        <div class="field"><label class="field-label">大奖播报阈值（倍率 ≥ / 返分 ≥）</label>
          <div style="display:flex;gap:6px;">
            <input id="inpFruitJpMult" type="number" min="5" max="500" value="${fc.jackpotMinMultiplier ?? 30}" title="最低倍率" />
            <input id="inpFruitJpPts" type="number" min="10" max="1000000" value="${fc.jackpotMinPoints ?? 300}" title="最低返分积分" />
          </div>
        </div>
      </div>

      <div style="display:flex;justify-content:space-between;align-items:center;margin-top:14px;flex-wrap:wrap;gap:8px;">
        <div style="display:flex;gap:6px;">
          <button class="btn btn-xs btn-danger" id="btnFruitResetToday">清空今日榜单</button>
          <button class="btn btn-xs btn-danger" id="btnFruitResetWeek">清空本周榜单</button>
          <button class="btn btn-xs btn-danger" id="btnFruitResetAll">清空全部流水</button>
        </div>
        <button class="btn btn-primary" id="btnSaveFruitCfg">保存水果机配置</button>
      </div>

      <div class="card-head" style="margin-top:18px;"><div class="card-title">最近游戏流水（最新 40 局）</div></div>
      <div class="table-wrap" style="max-height:260px;">
        <table>
          <thead><tr><th>时间</th><th>账号 / 角色</th><th>押注(分)</th><th>返分(分)</th><th>净输赢</th><th>开奖结果</th></tr></thead>
          <tbody>
            ${spins.length === 0 ? `<tr><td colspan="6" style="text-align:center;color:var(--muted);padding:18px;">暂无游玩流水</td></tr>` :
              spins.map(s => {
                const tile = (ov.board || [])[s.landingIndex];
                const resLbl = s.bonusLabel ? `GOOD LUCK · ${s.bonusLabel}` : (tile ? `${tile.name} ×${tile.multiplier}` : `#${s.landingIndex}`);
                return `<tr>
                  <td class="mono" style="font-size:11px;">${gm.fmtTime(s.utc)}</td>
                  <td><span class="mono">${gm.esc(s.account)}</span> / <strong>${gm.esc(s.characterName)}</strong></td>
                  <td class="mono">${s.totalBet}</td>
                  <td class="mono" style="color:${s.totalWin > 0 ? 'var(--amber)' : 'var(--muted)'};">${s.totalWin}</td>
                  <td class="mono" style="color:${s.netWin >= 0 ? 'var(--emerald)' : 'var(--rose)'};">${s.netWin >= 0 ? '+' : ''}${s.netWin}</td>
                  <td>${s.isJackpot ? '<span class="badge warn">大奖</span> ' : ''}${gm.esc(resLbl)}</td>
                </tr>`;
              }).join('')}
          </tbody>
        </table>
      </div>
    `;

    document.getElementById('btnSaveFruitCfg').onclick = async () => {
      const chosenPreset = document.getElementById('selFruitPreset').value;
      const payload = {
        expectedRevision: ov.revision,
        applyPreset: chosenPreset !== 'custom' && chosenPreset !== fc.preset ? chosenPreset : null,
        config: {
          ...fc,
          enabled: document.getElementById('swFruitEnabled').checked,
          broadcastToGame: document.getElementById('swFruitBroadcast').checked,
          ceraPerPoint: Math.max(1, Number(document.getElementById('inpFruitRate').value) || 100),
          dailyLimit: Math.max(0, Number(document.getElementById('inpFruitLimit').value) || 0),
          maxBetPerSymbol: Math.max(1, Number(document.getElementById('inpFruitMaxSym').value) || 99),
          maxTotalBet: Math.max(1, Number(document.getElementById('inpFruitMaxTot').value) || 500),
          jackpotMinMultiplier: Math.max(5, Number(document.getElementById('inpFruitJpMult').value) || 30),
          jackpotMinPoints: Math.max(10, Number(document.getElementById('inpFruitJpPts').value) || 300),
          preset: chosenPreset
        }
      };
      const r = await gm.api('/api/admin/fruit/config', { method: 'POST', body: JSON.stringify(payload) });
      if (r?.ok) {
        gm.toast(`水果机配置已保存（rev ${r.revision} · 理论 RTP ${r.theoreticalRtp}%）`, true);
        renderSingleSettingsPanel(pane, sub, stab, gm);
      } else {
        gm.toast(r?.error || '保存失败', false);
      }
    };
    const bindReset = (btnId, scope, label) => {
      document.getElementById(btnId).onclick = async () => {
        if (!confirm(`确认${label}？此操作不可撤销。`)) return;
        const r = await gm.api('/api/admin/fruit/reset-board', { method: 'POST', body: JSON.stringify({ scope }) });
        if (r?.ok) {
          gm.toast(`已清空 ${r.deleted} 条记录`, true);
          renderSingleSettingsPanel(pane, sub, stab, gm);
        }
      };
    };
    bindReset('btnFruitResetToday', 'today', '清空今日水果机榜单');
    bindReset('btnFruitResetWeek', 'week', '清空本周水果机榜单');
    bindReset('btnFruitResetAll', 'all', '清空全部水果机流水与排行榜');
    return;
  }

  // ==================== 17. 全服删档 ====================
  if (sub === 'wipe') {
    pane.innerHTML = `
      <div class="card-head"><div class="card-title" style="color:var(--rose);">全服删档（高危维护操作）</div></div>
      <div class="danger-banner">
        <strong>警告：此操作将清空游戏库全部玩家账号、角色、装备、背包、仓库、货币、邮件与公会数据！</strong><br/>
        执行前系统会自动对 <code>game.db</code> 与 <code>ops.db</code> 完成完整 SQLite 热备，并将原库归档保留；GM 配置与未使用 CDK 批次保留。
      </div>
      <div class="field" style="max-width:340px;">
        <label class="field-label">请输入精确确认口令：<code>确认删档</code></label>
        <input id="inpWipePhrase" type="text" placeholder="确认删档" />
      </div>
      <button class="btn btn-danger" id="btnExecWipe">先热备再执行全服删档</button>
    `;
    document.getElementById('btnExecWipe').onclick = async () => {
      const phrase = document.getElementById('inpWipePhrase').value.trim();
      if (phrase !== '确认删档') return gm.toast('请输入精确口令：确认删档', false);
      if (!confirm('最后一次确认：立即热备并清空 game.db 全部玩家数据？')) return;
      const r = await gm.api('/api/admin/wipe-server', { method: 'POST', body: JSON.stringify({ confirmPhrase: phrase }) });
      gm.toast(r?.message || r?.error || '完成', !!r?.ok);
    };
  }
}
