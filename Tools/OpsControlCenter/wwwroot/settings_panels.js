// 全服设置 16 大子面板（1:1 复刻 DNF90 GM 工具 v50 全服设置并深度适配 95JP ServerS5A9）
window.GM_SETTINGS_PANELS = [
  { id: 'helper_sell', label: '内辅与售卖' },
  { id: 'recharge', label: '商城充值' },
  { id: 'dungeon_rules', label: '副本规则与承伤' },
  { id: 'job_damage', label: '职业伤害配置' },
  { id: 'account_char', label: '账号与建角' },
  { id: 'guild_apply', label: '公会申请' },
  { id: 'fatigue', label: '疲劳设置' },
  { id: 'epic_drop', label: '史诗掉落' },
  { id: 'broadcast', label: '公告播报' },
  { id: 'power_rank', label: '战力排行榜' },
  { id: 'abyss_rank', label: '深渊排行榜' },
  { id: 'client_channel', label: '客户端与频道' },
  { id: 'raid_rules', label: '团本规则' },
  { id: 'inherit', label: '装备继承' },
  { id: 'privilege', label: '特权卡' },
  { id: 'wipe', label: '全服删档' }
];

window.renderSettingsModule = async function (container, gm) {
  const activeId = gm.state.settingsSub || 'helper_sell';
  container.innerHTML = `
    <div class="page-head">
      <div>
        <h2>全服设置</h2>
        <div class="sub">集中配置玩法规则、掉落倍率、特权卡、团本与服务端频道；保存后即时热更新至 95JP 服务端</div>
      </div>
      <div class="page-actions">
        <button class="btn btn-success" id="btnApply90Preset">⚡ 一键载入「轮回90」全套开服实配</button>
        <button class="btn" id="btnReloadOps">↻ 重新读取</button>
      </div>
    </div>
    <div class="settings-layout">
      <div class="settings-nav" id="settingsNav">
        ${window.GM_SETTINGS_PANELS.map(p => `
          <div class="settings-pill ${p.id === activeId ? 'active' : ''}" data-sub="${p.id}">
            <span>${gm.esc(p.label)}</span><span>›</span>
          </div>
        `).join('')}
      </div>
      <div class="settings-pane" id="settingsPane"><div style="color:var(--text-muted)">正在加载配置…</div></div>
    </div>
  `;

  document.querySelectorAll('#settingsNav .settings-pill').forEach(el => {
    el.onclick = () => {
      gm.state.settingsSub = el.dataset.sub;
      window.renderSettingsModule(container, gm);
    };
  });

  document.getElementById('btnReloadOps').onclick = async () => {
    gm.state.opsRulesCache = null;
    await window.renderSettingsModule(container, gm);
    gm.toast('已重新读取服务端最新配置', true);
  };

  document.getElementById('btnApply90Preset').onclick = async () => {
    if (!confirm('确认将「轮回90」全套实配（188/328疲劳、70%承伤、150%深渊掉落、史诗返点券、特权卡150%/100%/50%、团本二阶段代币券、装扮/宠物1金币售卖、附魔师收费、徽章提取器、装备继承）写入服务端吗？')) return;
    const loaded = await ensureOpsRules(gm, true);
    if (!loaded || !loaded.preset90Samsara) return gm.toast('无法获取服务端配置，请确认 DfoServer 正在运行', false);
    const saved = await saveOpsRules(gm, loaded.preset90Samsara);
    if (saved) await window.renderSettingsModule(container, gm);
  };

  const pane = document.getElementById('settingsPane');
  await renderSingleSettingsPanel(pane, activeId, gm);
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
    gm.toast('全服设置已保存并热生效！', true);
    gm.logOp('保存全服设置 -> OK (rev=' + (r.data?.revision ?? '?') + ')');
    return true;
  }
  gm.toast('保存失败: ' + (r?.error || '未知错误'), false);
  return false;
}

function toggleHtml(id, title, desc, checked) {
  return `
    <div class="toggle-row">
      <div class="toggle-info">
        <div class="t-title">${title}</div>
        <div class="t-desc">${desc}</div>
      </div>
      <label class="switch"><input type="checkbox" id="${id}" ${checked ? 'checked' : ''}><span class="slider"></span></label>
    </div>
  `;
}

async function renderSingleSettingsPanel(pane, sub, gm) {
  // 需要 DfoServer ops-rules 的面板
  const needsOps = ['helper_sell', 'recharge', 'dungeon_rules', 'job_damage', 'account_char', 'guild_apply', 'fatigue', 'epic_drop', 'broadcast', 'raid_rules', 'inherit', 'privilege'].includes(sub);
  const opsData = needsOps ? await ensureOpsRules(gm, false) : null;
  const cfg = opsData?.configuration;

  if (needsOps && !cfg) {
    pane.innerHTML = `<div class="warn-banner">游戏服务端（DfoServer）当前未运行或 GM 端口 23103 未就绪，请先前往「客户端与频道」启动服务端。</div>`;
    return;
  }

  // 1. 内辅与售卖（对齐截图 #3）
  if (sub === 'helper_sell') {
    const hs = cfg.helperSettings, ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">内辅与售卖</div></div>
      ${toggleHtml('swAutoFire', '允许内辅连发', '默认开启；保存后同步给登录器与 95JP 内置 AutoFire 连发模块。', hs.autoFire)}
      ${toggleHtml('swAbyssLoop', '允许助手深渊循环（无限深渊）', '默认允许；单人深渊完成并通过 95 内置助手触发循环，门票和疲劳照常扣除。', hs.abyssLoop)}
      ${toggleHtml('swQuickWarp', '允许助手快捷顺图', '控制快捷顺图权限；正常走门不受此开关影响。', hs.quickWarp)}
      ${toggleHtml('swAutoPickup', '允许助手自动拾取', '默认允许；玩家仍需在 95 内置助手自行开启并选择拾取品质。', hs.autoPickup)}
      ${toggleHtml('swAvatarSell', '允许售卖时装', '默认开启；装扮栏内每件售价 1 金币，锁定、过期及已穿戴时装不可出售（服务端真实生效）。', ss.npcAvatarSell)}
      ${toggleHtml('swPetSell', '允许售卖宠物', '默认开启；宠物栏内每件售价 1 金币，锁定、过期及出战宠物不可出售（服务端真实生效）。', ss.npcPetSell)}
      ${toggleHtml('swDragonRobe', '启用神器龙袍 1~4 期完整特效', '开启后支持全职业 56 套龙袍：城镇神兽骑乘/变形（Alt+2 或 /骑乘，全屏可见）、城镇/副本战斗形态（Alt+1 / Alt+3 / /变身）、城镇神兽伴随与副本 61+ 技能变身动画。', ss.dragonRobeEffectsEnabled !== false)}
      <div style="margin-top:14px;display:flex;justify-content:flex-end;">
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
      cfg.serverSettings.dragonRobeEffectsEnabled = document.getElementById('swDragonRobe').checked;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 2. 商城充值
  if (sub === 'recharge') {
    const rc = cfg.rechargeSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">商城充值</div></div>
      <div class="info-banner">开服安全策略：DfoServer 启动时默认强制关闭免费自助模拟充值（--allow-free-recharge Off，HTTP 403），点券/代币券仅可通过本 GM 后台或 CDK/活动排期发放。</div>
      ${toggleHtml('swRechargeOn', '启用外部充值链接入口', '开启后在公告与指引中展示服主配置的充值地址。', rc.enabled)}
      <div class="field" style="margin-top:12px;">
        <label class="field-label">充值网页 URL（可选）</label>
        <input id="inpRechargeUrl" type="text" value="${gm.esc(rc.url || '')}" placeholder="https://..." />
      </div>
      <div style="display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveRecharge">保存设置</button></div>
    `;
    document.getElementById('btnSaveRecharge').onclick = async () => {
      cfg.rechargeSettings = { enabled: document.getElementById('swRechargeOn').checked, url: document.getElementById('inpRechargeUrl').value.trim() };
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 3. 副本规则与承伤（对齐截图 #4）
  if (sub === 'dungeon_rules') {
    const ss = cfg.serverSettings;
    const rules = cfg.dungeonRules || [];
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">副本规则与承伤</div></div>
      <div class="card" style="background:var(--bg-panel-alt);margin-bottom:12px;">
        <div class="grid-eq-2">
          <div>
            <label class="field-label">全局怪物承伤 (%)</label>
            <input id="inpMonsterDmg" type="number" min="1" max="500" value="${ss.monsterDamagePercent}" />
          </div>
          <div style="font-size:12px;color:var(--text-muted);display:flex;flex-direction:column;justify-content:center;">
            <strong>指定副本优先，未指定时继承全局</strong>
            <span>单副本 100% 即原伤害，不与全局叠乘；90「轮回」开服默认为 70%。</span>
          </div>
        </div>
      </div>
      <div class="card-head">
        <div class="card-title">指定副本覆盖规则 <span class="card-hint">${rules.length} 个已配置副本</span></div>
        <button class="btn btn-sm btn-primary" id="btnAddDgnRule">+ 添加副本配置</button>
      </div>
      <div class="table-wrap" style="max-height:280px;">
        <table>
          <thead><tr><th>副本 / ID</th><th>角色每日/每周</th><th>账号每日/每周</th><th>入场金币</th><th>门票ID×数</th><th>承伤%</th><th>操作</th></tr></thead>
          <tbody>
            ${rules.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-dim);padding:24px;">尚未添加指定副本配置，未添加的副本使用默认规则。</td></tr>` :
              rules.map((r, i) => `
                <tr>
                  <td>${gm.esc(r.name || '副本')} <span class="item-id">#${r.dungeonId}</span></td>
                  <td>${r.charDailyLimit || '不限'} / ${r.charWeeklyLimit || '不限'}</td>
                  <td>${r.accountDailyLimit || '不限'} / ${r.accountWeeklyLimit || '不限'}</td>
                  <td>${r.entryGold}</td>
                  <td>${r.ticketItemId > 0 ? `${r.ticketItemId} × ${r.ticketCount}` : '-'}</td>
                  <td>${r.monsterDamagePercent}%</td>
                  <td><button class="btn btn-sm btn-danger" data-del-dgn="${i}">删除</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
      <div style="margin-top:12px;display:flex;justify-content:flex-end;">
        <button class="btn btn-primary" id="btnSaveDgnRules">保存设置</button>
      </div>
    `;
    pane.querySelectorAll('[data-del-dgn]').forEach(b => {
      b.onclick = () => { cfg.dungeonRules.splice(Number(b.dataset.delDgn), 1); renderSingleSettingsPanel(pane, sub, gm); };
    });
    document.getElementById('btnAddDgnRule').onclick = () => {
      gm.openModal('添加指定副本规则', `
        <div class="grid-eq-2">
          <div class="field"><label class="field-label">副本 ID</label><input id="mDgnId" type="number" value="530" /></div>
          <div class="field"><label class="field-label">副本备注名</label><input id="mDgnName" type="text" value="自定义副本" /></div>
          <div class="field"><label class="field-label">角色每日上限(0不限)</label><input id="mDgnCD" type="number" value="0" /></div>
          <div class="field"><label class="field-label">角色每周上限(0不限)</label><input id="mDgnCW" type="number" value="0" /></div>
          <div class="field"><label class="field-label">账号每日上限(0不限)</label><input id="mDgnAD" type="number" value="0" /></div>
          <div class="field"><label class="field-label">账号每周上限(0不限)</label><input id="mDgnAW" type="number" value="0" /></div>
          <div class="field"><label class="field-label">入场金币</label><input id="mDgnGold" type="number" value="0" /></div>
          <div class="field"><label class="field-label">单副本承伤 (%)</label><input id="mDgnPct" type="number" value="70" /></div>
          <div class="field"><label class="field-label">门票道具 ID (0无)</label><input id="mDgnTid" type="number" value="0" /></div>
          <div class="field"><label class="field-label">门票扣除数量</label><input id="mDgnTcnt" type="number" value="0" /></div>
        </div>
      `, () => {
        const id = Number(document.getElementById('mDgnId').value);
        if (!id || id <= 0) return gm.toast('请输入有效副本 ID', false);
        cfg.dungeonRules.push({
          dungeonId: id, name: document.getElementById('mDgnName').value.trim() || `副本${id}`,
          charDailyLimit: Number(document.getElementById('mDgnCD').value) || 0,
          charWeeklyLimit: Number(document.getElementById('mDgnCW').value) || 0,
          accountDailyLimit: Number(document.getElementById('mDgnAD').value) || 0,
          accountWeeklyLimit: Number(document.getElementById('mDgnAW').value) || 0,
          entryGold: Number(document.getElementById('mDgnGold').value) || 0,
          ticketItemId: Number(document.getElementById('mDgnTid').value) || 0,
          ticketCount: Number(document.getElementById('mDgnTcnt').value) || 0,
          keepMaterialId: 0,
          monsterDamagePercent: Number(document.getElementById('mDgnPct').value) || 100
        });
        gm.closeModal();
        renderSingleSettingsPanel(pane, sub, gm);
      });
    };
    document.getElementById('btnSaveDgnRules').onclick = async () => {
      cfg.serverSettings.monsterDamagePercent = Number(document.getElementById('inpMonsterDmg').value) || 70;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 4. 职业伤害配置
  if (sub === 'job_damage') {
    const list = cfg.jobDamageRules || [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">职业伤害配置</div>
        <button class="btn btn-sm btn-primary" id="btnAddJobDmg">+ 添加职业倍率</button>
      </div>
      <div class="info-banner">按基础职业编号与转职分支配置伤害修正（100% = 原伤害），保存后持久化写入服务端 ops-rules.json。</div>
      <div class="table-wrap" style="max-height:320px;">
        <table>
          <thead><tr><th>职业ID</th><th>转职分支</th><th>名称</th><th>伤害倍率 (%)</th><th>操作</th></tr></thead>
          <tbody>
            ${list.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:24px;">暂无职业伤害覆盖，全部职业均为 100%。</td></tr>` :
              list.map((r, i) => `
                <tr>
                  <td>${r.job}</td><td>${r.growType}</td><td>${gm.esc(r.name)}</td>
                  <td><input type="number" min="0" max="10000" value="${r.damagePercent}" style="width:90px" data-jd-idx="${i}" /></td>
                  <td><button class="btn btn-sm btn-danger" data-del-jd="${i}">移除</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
      <div style="margin-top:12px;display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveJobDmg">保存配置</button></div>
    `;
    pane.querySelectorAll('[data-jd-idx]').forEach(inp => { inp.onchange = () => { cfg.jobDamageRules[Number(inp.dataset.jdIdx)].damagePercent = Number(inp.value) || 100; }; });
    pane.querySelectorAll('[data-del-jd]').forEach(b => { b.onclick = () => { cfg.jobDamageRules.splice(Number(b.dataset.delJd), 1); renderSingleSettingsPanel(pane, sub, gm); }; });
    document.getElementById('btnAddJobDmg').onclick = () => {
      gm.openModal('添加职业伤害配置', `
        <div class="grid-eq-2">
          <div class="field"><label class="field-label">基础职业 Job (0-15)</label><input id="mJdJob" type="number" value="0" /></div>
          <div class="field"><label class="field-label">转职 GrowType (0-5)</label><input id="mJdGrow" type="number" value="1" /></div>
          <div class="field"><label class="field-label">职业备注名</label><input id="mJdName" type="text" value="剑魂" /></div>
          <div class="field"><label class="field-label">伤害倍率 (%)</label><input id="mJdPct" type="number" value="110" /></div>
        </div>
      `, () => {
        cfg.jobDamageRules.push({
          job: Number(document.getElementById('mJdJob').value) || 0,
          growType: Number(document.getElementById('mJdGrow').value) || 0,
          name: document.getElementById('mJdName').value.trim() || '自定义职业',
          damagePercent: Number(document.getElementById('mJdPct').value) || 100
        });
        gm.closeModal();
        renderSingleSettingsPanel(pane, sub, gm);
      });
    };
    document.getElementById('btnSaveJobDmg').onclick = () => saveOpsRules(gm, cfg);
    return;
  }

  // 5. 账号与建角（注册策略 + 邀请码 + 每日建角上限）
  if (sub === 'account_char') {
    const [polRes, invRes] = await Promise.all([gm.api('/api/admin/register-policy'), gm.api('/api/admin/invites')]);
    const pol = polRes?.policy || { mode: 'open', maxPerIp: 1, bonusEnabled: true, bonusPoints: 1000, bonusCurrency: 'cera', multiOpenEnabled: false };
    const invites = invRes?.invites || [];
    const ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">账号与建角 · 注册策略与邀请码</div></div>
      <div class="grid-eq-3">
        <div class="field"><label class="field-label">注册模式</label>
          <select id="selRegMode">
            <option value="open" ${pol.mode === 'open' ? 'selected' : ''}>开放注册 (open)</option>
            <option value="invite" ${pol.mode === 'invite' ? 'selected' : ''}>仅邀请码注册 (invite)</option>
            <option value="closed" ${pol.mode === 'closed' ? 'selected' : ''}>暂停注册 (closed)</option>
          </select>
        </div>
        <div class="field"><label class="field-label">同 IP 注册账号上限 (0不限)</label><input id="inpMaxIp" type="number" value="${pol.maxPerIp}" /></div>
        <div class="field"><label class="field-label">每日建角上限 (-1 不限)</label><input id="inpDailyChar" type="number" value="${ss.dailyCharacterLimit}" /></div>
      </div>
      <div class="grid-eq-3">
        <div class="field"><label class="field-label">注册新手礼点券数</label><input id="inpRegBonus" type="number" value="${pol.bonusPoints}" /></div>
        <div class="field"><label class="field-label">新手礼币种</label>
          <select id="selRegCur">
            <option value="cera" ${pol.bonusCurrency === 'cera' ? 'selected' : ''}>点券 (cera)</option>
            <option value="token_cera" ${pol.bonusCurrency !== 'cera' ? 'selected' : ''}>代币券 (token_cera)</option>
          </select>
        </div>
        <div class="field" style="display:flex;align-items:flex-end;gap:12px;">
          <label style="display:flex;align-items:center;gap:6px;cursor:pointer;"><input type="checkbox" id="chkRegBonusOn" ${pol.bonusEnabled ? 'checked' : ''} /> 启用注册新手礼（进游戏输 /新手礼 领取）</label>
        </div>
      </div>
      <div style="display:flex;justify-content:flex-end;margin-bottom:14px;"><button class="btn btn-primary" id="btnSaveRegPol">保存注册与建角策略</button></div>
      <div class="card-head">
        <div class="card-title">邀请码管理 <span class="card-hint">共 ${invites.length} 条</span></div>
        <button class="btn btn-sm btn-primary" id="btnNewInvite">+ 批量生成邀请码</button>
      </div>
      <div class="table-wrap" style="max-height:220px;">
        <table>
          <thead><tr><th>邀请码</th><th>已用/上限</th><th>备注</th><th>状态</th><th>操作</th></tr></thead>
          <tbody>
            ${invites.length === 0 ? `<tr><td colspan="5" style="text-align:center;color:var(--text-dim);padding:16px;">暂无邀请码</td></tr>` :
              invites.map(iv => `
                <tr>
                  <td style="font-family:Consolas,monospace;font-weight:600;">${gm.esc(iv.code)}</td>
                  <td>${iv.usedCount} / ${iv.maxUses}</td>
                  <td>${gm.esc(iv.note || '-')}</td>
                  <td><span class="badge ${iv.disabled ? 'badge-danger' : 'badge-online'}">${iv.disabled ? '禁用' : '可用'}</span></td>
                  <td><button class="btn btn-sm" data-inv-tog="${gm.esc(iv.code)}" data-dis="${iv.disabled ? '0' : '1'}">${iv.disabled ? '启用' : '禁用'}</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    `;
    document.getElementById('btnSaveRegPol').onclick = async () => {
      const nextPol = {
        mode: document.getElementById('selRegMode').value,
        maxPerIp: Number(document.getElementById('inpMaxIp').value) || 0,
        bonusEnabled: document.getElementById('chkRegBonusOn').checked,
        bonusPoints: Number(document.getElementById('inpRegBonus').value) || 0,
        bonusCurrency: document.getElementById('selRegCur').value,
        multiOpenEnabled: pol.multiOpenEnabled
      };
      await gm.api('/api/admin/register-policy', { method: 'POST', body: JSON.stringify(nextPol) });
      cfg.serverSettings.dailyCharacterLimit = Number(document.getElementById('inpDailyChar').value);
      await saveOpsRules(gm, cfg);
    };
    document.getElementById('btnNewInvite').onclick = () => {
      gm.openModal('生成注册邀请码', `
        <div class="grid-eq-2">
          <div class="field"><label class="field-label">生成数量</label><input id="mInvCnt" type="number" value="10" /></div>
          <div class="field"><label class="field-label">单码可用次数</label><input id="mInvMax" type="number" value="1" /></div>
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
          gm.toast(`已生成 ${res.codes.length} 个邀请码`, true);
          renderSingleSettingsPanel(pane, sub, gm);
        }
      });
    };
    pane.querySelectorAll('[data-inv-tog]').forEach(b => {
      b.onclick = async () => {
        await gm.api(`/api/admin/invites/${encodeURIComponent(b.dataset.invTog)}/toggle`, { method: 'POST', body: JSON.stringify({ disabled: b.dataset.dis === '1' }) });
        renderSingleSettingsPanel(pane, sub, gm);
      };
    });
    return;
  }

  // 6. 公会申请
  if (sub === 'guild_apply') {
    const ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">公会申请与退会限制</div></div>
      ${toggleHtml('swAutoGuild', '启用新角色自动加入指定公会', '开启后新创建或无公会角色可自动加入下方目标公会 ID。', ss.autoGuildEnabled)}
      ${toggleHtml('swNoLeaveGuild', '禁止玩家主动退出公会', '90「轮回」开服实配默认开启，防止恶意刷公会奖励。', ss.guildLeaveDisabled)}
      <div class="field" style="margin-top:12px;max-width:260px;">
        <label class="field-label">目标自动入会公会 ID</label>
        <input id="inpAutoGuildId" type="number" min="1" value="${ss.autoGuildId}" />
      </div>
      <div style="display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveGuild">保存设置</button></div>
    `;
    document.getElementById('btnSaveGuild').onclick = async () => {
      cfg.serverSettings.autoGuildEnabled = document.getElementById('swAutoGuild').checked;
      cfg.serverSettings.guildLeaveDisabled = document.getElementById('swNoLeaveGuild').checked;
      cfg.serverSettings.autoGuildId = Number(document.getElementById('inpAutoGuildId').value) || 1;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 7. 疲劳设置
  if (sub === 'fatigue') {
    const ss = cfg.serverSettings;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">疲劳设置与经验倍率</div></div>
      <div class="info-banner">修改后立即热生效，并影响每日 06:00（UTC+8）疲劳重置与新建角色初始疲劳。90「轮回」实配：普通 188 / 黑钻 328。</div>
      <div class="grid-eq-3">
        <div class="field"><label class="field-label">普通疲劳上限 (1–999)</label><input id="inpNormFt" type="number" min="1" max="999" value="${ss.normalFatigueLimit}" /></div>
        <div class="field"><label class="field-label">黑钻疲劳上限 (1–999)</label><input id="inpBdFt" type="number" min="1" max="999" value="${ss.blackDiamondFatigueLimit}" /></div>
        <div class="field"><label class="field-label">组队击杀经验倍率 (%)</label><input id="inpPartyExp" type="number" min="1" max="1000" value="${ss.partyMonsterExpPercent}" /></div>
      </div>
      <div style="display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveFatigue">保存设置</button></div>
    `;
    document.getElementById('btnSaveFatigue').onclick = async () => {
      cfg.serverSettings.normalFatigueLimit = Number(document.getElementById('inpNormFt').value) || 188;
      cfg.serverSettings.blackDiamondFatigueLimit = Number(document.getElementById('inpBdFt').value) || 328;
      cfg.serverSettings.partyMonsterExpPercent = Number(document.getElementById('inpPartyExp').value) || 100;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 8. 史诗掉落
  if (sub === 'epic_drop') {
    const ss = cfg.serverSettings;
    const tiers = (ss.epicCeraRewards && ss.epicCeraRewards.length) ? ss.epicCeraRewards.join(',') : '50,55,60,65,70,75,80';
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">史诗掉落与出货返点券</div></div>
      <div class="grid-eq-3">
        <div class="field"><label class="field-label">深渊装备数量倍率 (%)</label><input id="inpHellPct" type="number" min="0" max="1000" value="${ss.hellEquipmentCountPercent}" /></div>
        <div class="field"><label class="field-label">史诗掉落返利币种</label>
          <select id="selEpicCur">
            <option value="cera" ${ss.epicRewardCurrency === 'cera' ? 'selected' : ''}>点券 (cera)</option>
            <option value="token_cera" ${ss.epicRewardCurrency === 'token_cera' || ss.epicRewardCurrency === 'token-cera' ? 'selected' : ''}>代币券 (token_cera)</option>
          </select>
        </div>
        <div class="field"><label class="field-label">返利随机档位（逗号分隔）</label><input id="inpEpicTiers" type="text" value="${gm.esc(tiers)}" /></div>
      </div>
      ${toggleHtml('swEpicCera', '开启深渊史诗拾取返点券', '玩家在副本拾取史诗装备时，服务端自动按上述随机档位向账号实时发放点券/代币券，并写入深渊排行榜。', ss.epicCeraRewardEnabled)}
      ${toggleHtml('swEpicAnn', '开启全服史诗出货公告', '拾取史诗装备时全服公告播报。', ss.epicAnnouncement)}
      <div style="margin-top:12px;display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveEpic">保存设置</button></div>
    `;
    document.getElementById('btnSaveEpic').onclick = async () => {
      const arr = document.getElementById('inpEpicTiers').value.split(',').map(x => Number(x.trim())).filter(n => !isNaN(n) && n >= 0);
      cfg.serverSettings.hellEquipmentCountPercent = Number(document.getElementById('inpHellPct').value) || 150;
      cfg.serverSettings.epicRewardCurrency = document.getElementById('selEpicCur').value;
      cfg.serverSettings.epicCeraRewards = arr.length ? arr : [50, 55, 60, 65, 70, 75, 80];
      cfg.serverSettings.epicCeraRewardEnabled = document.getElementById('swEpicCera').checked;
      cfg.serverSettings.epicAnnouncement = document.getElementById('swEpicAnn').checked;
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 9. 公告播报（全服广播 + 开关 + 登录器公告）
  if (sub === 'broadcast') {
    const ss = cfg.serverSettings;
    const nRes = await gm.api('/api/admin/notices');
    const notices = nRes?.notices || [];
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">公告播报 · 游戏内即时广播与登录器公告</div></div>
      <div class="card" style="background:var(--bg-panel-alt);margin-bottom:12px;">
        <div class="field"><label class="field-label">发送游戏内全服跑马灯公告（所有在线玩家立刻弹窗可见）</label>
          <div class="form-row">
            <input id="inpBcastMsg" type="text" placeholder="输入全服公告内容（1–200字符）" />
            <button class="btn btn-primary" id="btnSendBcast">立即全服播报</button>
          </div>
        </div>
      </div>
      ${toggleHtml('swAnnClear', '团本通关公告', '攻坚队通关安徒恩/卢克/漩涡/普雷时全服公告。', ss.clearAnnouncement)}
      ${toggleHtml('swAnnInf', '无限深渊公告', '触发无限深渊出货播报。', ss.infiniteAbyssAnnouncement)}
      ${toggleHtml('swAnnInc', '未完成/保底公告', '特殊副本阶段播报开关。', ss.incompleteAnnouncement)}
      <div style="margin:10px 0 16px;display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveAnnSw">保存播报开关</button></div>
      <div class="card-head">
        <div class="card-title">玩家登录器公告列表</div>
        <button class="btn btn-sm btn-primary" id="btnAddNotice">+ 发布登录器公告</button>
      </div>
      <div class="table-wrap" style="max-height:200px;">
        <table>
          <thead><tr><th>标题</th><th>内容</th><th>置顶</th><th>操作</th></tr></thead>
          <tbody>
            ${notices.map(n => `
              <tr>
                <td><strong>${gm.esc(n.title)}</strong></td>
                <td style="color:var(--text-muted)">${gm.esc((n.content || '').slice(0, 70))}</td>
                <td>${n.pinned ? '<span class="badge badge-blue">置顶</span>' : '-'}</td>
                <td><button class="btn btn-sm btn-danger" data-del-notice="${n.id}">删除</button></td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>
    `;
    document.getElementById('btnSendBcast').onclick = async () => {
      const msg = document.getElementById('inpBcastMsg').value.trim();
      if (!msg) return gm.toast('请输入公告内容', false);
      const r = await gm.api('/api/admin/gm/broadcast', { method: 'POST', body: JSON.stringify({ target: 'all', message: msg, confirm: true }) });
      if (r?.ok) { gm.toast('全服公告已下发！', true); document.getElementById('inpBcastMsg').value = ''; }
      else gm.toast('播报失败: ' + (r?.error || '未知错误'), false);
    };
    document.getElementById('btnSaveAnnSw').onclick = async () => {
      cfg.serverSettings.clearAnnouncement = document.getElementById('swAnnClear').checked;
      cfg.serverSettings.infiniteAbyssAnnouncement = document.getElementById('swAnnInf').checked;
      cfg.serverSettings.incompleteAnnouncement = document.getElementById('swAnnInc').checked;
      await saveOpsRules(gm, cfg);
    };
    document.getElementById('btnAddNotice').onclick = () => {
      gm.openModal('发布登录器公告', `
        <div class="field"><label class="field-label">公告标题</label><input id="mNotTitle" type="text" value="系统公告" /></div>
        <div class="field"><label class="field-label">公告正文</label><textarea id="mNotBody" rows="4" placeholder="输入将显示在玩家登录器右侧的公告内容…"></textarea></div>
        <label style="display:flex;align-items:center;gap:6px;"><input type="checkbox" id="mNotPin" checked /> 置顶显示</label>
      `, async () => {
        const r = await gm.api('/api/admin/notices', {
          method: 'POST',
          body: JSON.stringify({ title: document.getElementById('mNotTitle').value.trim(), content: document.getElementById('mNotBody').value.trim(), category: 'notice', pinned: document.getElementById('mNotPin').checked })
        });
        if (r?.ok) { gm.closeModal(); gm.toast('公告已发布', true); renderSingleSettingsPanel(pane, sub, gm); }
      });
    };
    pane.querySelectorAll('[data-del-notice]').forEach(b => {
      b.onclick = async () => { await gm.api('/api/admin/notices/' + b.dataset.delNotice, { method: 'DELETE' }); renderSingleSettingsPanel(pane, sub, gm); };
    });
    return;
  }

  // 10. 战力排行榜
  if (sub === 'power_rank') {
    const r = await gm.api('/api/admin/power-ranking?limit=100');
    const rows = r?.data || [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">全服战力排行榜（实时读取 ServerS5A9 CombatPowerService）</div>
        <button class="btn btn-sm" id="btnRefPow">↻ 刷新榜单</button>
      </div>
      <div class="info-banner">玩家在游戏内普通聊天输入 <code>/战力榜</code> 可随时查看 Top10，输入 <code>#战力</code> 可计算个人详细战斗力并自动更新排名。</div>
      <div class="table-wrap" style="max-height:420px;">
        <table>
          <thead><tr><th>排名</th><th>角色名</th><th>所属账号</th><th>职业</th><th>等级</th><th>实时战力</th><th>状态</th></tr></thead>
          <tbody>
            ${rows.length === 0 ? `<tr><td colspan="7" style="text-align:center;color:var(--text-dim);padding:24px;">暂无角色数据</td></tr>` :
              rows.map(x => `
                <tr>
                  <td><strong>#${x.rank}</strong></td>
                  <td><strong>${gm.esc(x.characterName)}</strong></td>
                  <td>${gm.esc(x.account)}</td>
                  <td>${gm.esc(x.profession)}</td>
                  <td>Lv.${x.level}</td>
                  <td style="color:#60a5fa;font-weight:700;">${Number(x.power).toLocaleString()}</td>
                  <td><span class="badge ${x.online ? 'badge-online' : 'badge-offline'}">${x.online ? '在线' : '离线'}</span></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    `;
    document.getElementById('btnRefPow').onclick = () => renderSingleSettingsPanel(pane, sub, gm);
    return;
  }

  // 11. 深渊排行榜
  if (sub === 'abyss_rank') {
    const wk = gm.state.abyssWeek || '';
    const r = await gm.api('/api/admin/abyss-ranking' + (wk ? '?week=' + encodeURIComponent(wk) : ''));
    const weeks = r?.weeks || [];
    const rows = r?.rows || [];
    pane.innerHTML = `
      <div class="card-head">
        <div class="card-title">深渊史诗出货排行榜（周期：${gm.esc(r?.currentWeek || '-')}）</div>
        <div class="form-row">
          <select id="selAbyssWk" style="width:140px;">${weeks.map(w => `<option value="${gm.esc(w)}" ${w === r?.currentWeek ? 'selected' : ''}>${gm.esc(w)}</option>`).join('')}</select>
          <button class="btn btn-sm" id="btnRefAbyss">↻ 刷新</button>
        </div>
      </div>
      <div class="info-banner">每当玩家拾取史诗，DfoServer 实时写入事件流并由控制中心自动统计周榜。玩家游戏内输入 <code>/深渊榜</code> 即可查看本周榜单。</div>
      <div class="table-wrap" style="max-height:420px;">
        <table>
          <thead><tr><th>排名</th><th>角色名</th><th>账号</th><th>史诗件数</th><th>累计返点券</th><th>最近出货</th></tr></thead>
          <tbody>
            ${rows.length === 0 ? `<tr><td colspan="6" style="text-align:center;color:var(--text-dim);padding:24px;">本周暂无史诗出货记录</td></tr>` :
              rows.map(x => `
                <tr>
                  <td><strong>#${x.rank}</strong></td>
                  <td><strong>${gm.esc(x.characterName)}</strong></td>
                  <td>${gm.esc(x.account)}</td>
                  <td style="color:#fbbf24;font-weight:700;">${x.epics} 件</td>
                  <td style="color:#4ade80;">${Number(x.ceraRewarded).toLocaleString()}</td>
                  <td>${gm.esc(x.lastItemName || '-')}</td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    `;
    document.getElementById('selAbyssWk').onchange = e => { gm.state.abyssWeek = e.target.value; renderSingleSettingsPanel(pane, sub, gm); };
    document.getElementById('btnRefAbyss').onclick = () => renderSingleSettingsPanel(pane, sub, gm);
    return;
  }

  // 12. 客户端与频道（服务端启停、日志、宽屏切换、6路更新清单、SQLite热备、改密）
  if (sub === 'client_channel') {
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
        <div class="card-title">客户端与频道 · 服务端控制与热更新中心</div>
        <div class="form-row">
          <button class="btn btn-sm btn-success" id="btnSrvStart">▶ 启动 DfoServer</button>
          <button class="btn btn-sm btn-danger" id="btnSrvStop">■ 优雅停服</button>
          <button class="btn btn-sm btn-primary" id="btnSrvRestart">↻ 重启服务端</button>
        </div>
      </div>
      <div class="grid-eq-4" style="margin-bottom:12px;">
        <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">服务端状态</div><div style="font-size:15px;font-weight:700;margin-top:4px;color:${ov?.gameReachable ? '#4ade80' : '#f87171'}">${ov?.gameReachable ? '运行中 PID ' + (st?.pid ?? '') : '已停止'}</div></div>
        <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">当前在线</div><div style="font-size:15px;font-weight:700;margin-top:4px;">${st?.online ?? 0} 人</div></div>
        <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">显示世界几何</div><div style="font-size:15px;font-weight:700;margin-top:4px;color:#60a5fa">${mode === 'wide' ? '真宽屏 16:9 (wide)' : '经典原生 4:3 (native)'}</div></div>
        <div class="card" style="background:var(--bg-panel-alt)"><div class="card-hint">6路热更新补丁数</div><div style="font-size:15px;font-weight:700;margin-top:4px;">${files.length} 项 (${gm.esc(upd?.manifest?.version || '-')})</div></div>
      </div>
      <div class="grid-eq-2" style="margin-bottom:12px;">
        <div class="card" style="background:var(--bg-panel-alt)">
          <div class="card-title" style="margin-bottom:8px;">显示模式切换（服务端与客户端必须一致）</div>
          <div class="form-row">
            <button class="btn btn-sm ${mode === 'wide' ? 'btn-primary' : ''}" id="btnModeWide">真宽屏 16:9 (wide)</button>
            <button class="btn btn-sm ${mode === 'native' ? 'btn-primary' : ''}" id="btnModeNative">经典原生 4:3 (native)</button>
            <button class="btn btn-sm" id="btnRefreshUpd" style="margin-left:auto;">↻ 刷新 6 路热更新清单</button>
          </div>
        </div>
        <div class="card" style="background:var(--bg-panel-alt)">
          <div class="card-title" style="margin-bottom:8px;">SQLite 数据库热备与安全</div>
          <div class="form-row">
            <button class="btn btn-sm btn-primary" id="btnBackupNow">💾 立即执行热备 (${backups.length} 份)</button>
            <button class="btn btn-sm" id="btnChgAdminPwd">🔑 修改管理员密码</button>
          </div>
        </div>
      </div>
      <div class="card-title" style="margin-bottom:6px;">服务端实时控制台日志</div>
      <div class="log-viewer" id="srvLogViewer">${gm.esc((logs?.lines || []).join('\n') || '暂无日志')}</div>
    `;
    const act = async a => {
      const res = await gm.api('/api/admin/process/' + a, { method: 'POST' });
      gm.toast(res?.message || (res?.ok ? '操作成功' : '操作失败'), !!res?.ok);
      setTimeout(() => renderSingleSettingsPanel(pane, sub, gm), 1500);
    };
    document.getElementById('btnSrvStart').onclick = () => act('start');
    document.getElementById('btnSrvStop').onclick = () => { if (confirm('确认优雅停止 DfoServer？')) act('stop'); };
    document.getElementById('btnSrvRestart').onclick = () => { if (confirm('确认重启 DfoServer？')) act('restart'); };
    const swMode = async m => {
      const res = await gm.api('/api/admin/display-mode', { method: 'POST', body: JSON.stringify({ mode: m }) });
      gm.toast(res?.message || '切换完成', !!res?.ok);
      renderSingleSettingsPanel(pane, sub, gm);
    };
    document.getElementById('btnModeWide').onclick = () => swMode('wide');
    document.getElementById('btnModeNative').onclick = () => swMode('native');
    document.getElementById('btnRefreshUpd').onclick = async () => {
      const res = await gm.api('/api/admin/updates/refresh', { method: 'POST' });
      gm.toast(res?.ok ? `清单已刷新，共 ${res.manifest.files.length} 个文件` : '刷新失败', !!res?.ok);
      renderSingleSettingsPanel(pane, sub, gm);
    };
    document.getElementById('btnBackupNow').onclick = async () => {
      const res = await gm.api('/api/admin/backups/now', { method: 'POST' });
      gm.toast(res?.message || '热备完成', !!res?.ok);
      renderSingleSettingsPanel(pane, sub, gm);
    };
    document.getElementById('btnChgAdminPwd').onclick = () => {
      gm.openModal('修改管理员密码', `
        <div class="field"><label class="field-label">当前密码</label><input id="mOldPwd" type="password" /></div>
        <div class="field"><label class="field-label">新密码（至少 6 位）</label><input id="mNewPwd" type="password" /></div>
      `, async () => {
        const res = await gm.api('/api/admin/password', { method: 'POST', body: JSON.stringify({ oldPassword: document.getElementById('mOldPwd').value, newPassword: document.getElementById('mNewPwd').value }) });
        if (res?.ok) { gm.closeModal(); gm.toast('管理员密码修改成功', true); }
        else gm.toast(res?.error || '修改失败', false);
      });
    };
    return;
  }

  // 13. 团本规则
  if (sub === 'raid_rules') {
    const rr = cfg.raidRules;
    const fmtW = arr => (arr || []).map(x => `${x.value}:${x.weight}`).join(', ');
    const parseW = str => str.split(',').map(s => s.trim().split(':')).filter(p => p.length === 2).map(p => ({ value: Number(p[0]), weight: Number(p[1]) })).filter(x => x.value >= 0 && x.weight > 0);
    const rules = rr.rules || [
      { id: 'anton', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 30, accountDailyLimit: 10 },
      { id: 'luke', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 20, accountDailyLimit: 10 },
      { id: 'fiendwar', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 20, accountDailyLimit: 10 },
      { id: 'prey', openDays: [1,2,3,4,5,6,0], resetWeekday: 4, resetTime: '06:00', timeLimitMinutes: 60, characterWeeklyLimit: 10, accountWeeklyLimit: 20, accountDailyLimit: 10 }
    ];
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">团本规则与二阶段额外代币券礼盒</div></div>
      ${toggleHtml('swRaidP2', '启用团本二阶段通关额外发奖（90「轮回」实配）', '攻坚队二阶段通关时自动按下方权重随机额外发放代币券礼盒（默认 840266003）。', rr.phase2BonusEnabled)}
      <div class="grid-eq-3" style="margin-top:10px;">
        <div class="field"><label class="field-label">次数扣减模式</label>
          <select id="selRaidMode"><option value="entry" ${rr.countMode === 'entry' ? 'selected' : ''}>入场扣减 (entry)</option><option value="clear" ${rr.countMode === 'clear' ? 'selected' : ''}>通关扣减 (clear)</option></select>
        </div>
        <div class="field"><label class="field-label">二阶段额外奖励道具 ID</label><input id="inpRaidItem" type="number" value="${rr.phase2BonusItemId}" /></div>
      </div>
      <div class="grid-eq-2">
        <div class="field"><label class="field-label">安徒恩二阶段权重（数量:权重）</label><input id="inpWAnton" type="text" value="${gm.esc(fmtW(rr.antonPhase2Weights))}" /></div>
        <div class="field"><label class="field-label">卢克二阶段权重（数量:权重）</label><input id="inpWLuke" type="text" value="${gm.esc(fmtW(rr.lukePhase2Weights))}" /></div>
        <div class="field"><label class="field-label">超时空漩涡二阶段权重</label><input id="inpWFiend" type="text" value="${gm.esc(fmtW(rr.fiendwarPhase2Weights))}" /></div>
        <div class="field"><label class="field-label">普雷二阶段权重</label><input id="inpWPrey" type="text" value="${gm.esc(fmtW(rr.preyPhase2Weights))}" /></div>
      </div>
      <div class="table-wrap" style="margin-top:8px;">
        <table>
          <thead><tr><th>团本</th><th>限时(分)</th><th>角色周上限</th><th>账号周上限</th><th>账号日上限</th><th>重置时刻</th></tr></thead>
          <tbody>
            ${rules.map((r, i) => `
              <tr>
                <td><strong>${gm.esc(r.id.toUpperCase())}</strong></td>
                <td><input type="number" value="${r.timeLimitMinutes}" style="width:70px" data-rr="${i}:timeLimitMinutes" /></td>
                <td><input type="number" value="${r.characterWeeklyLimit}" style="width:70px" data-rr="${i}:characterWeeklyLimit" /></td>
                <td><input type="number" value="${r.accountWeeklyLimit}" style="width:70px" data-rr="${i}:accountWeeklyLimit" /></td>
                <td><input type="number" value="${r.accountDailyLimit}" style="width:70px" data-rr="${i}:accountDailyLimit" /></td>
                <td>${gm.esc(r.resetTime || '06:00')}</td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>
      <div style="margin-top:12px;display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveRaid">保存团本规则</button></div>
    `;
    pane.querySelectorAll('[data-rr]').forEach(inp => {
      inp.onchange = () => { const [i, f] = inp.dataset.rr.split(':'); rules[Number(i)][f] = Number(inp.value) || 0; };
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

  // 14. 装备继承（含附魔师收费与徽章提取器）
  if (sub === 'inherit') {
    const ei = cfg.equipmentInheritance, ef = cfg.enchanterFee, ex = cfg.emblemExtractor;
    pane.innerHTML = `
      <div class="card-head"><div class="card-title">装备继承 · 附魔师经验收费 · 徽章提取器</div></div>
      ${toggleHtml('swInheritOn', '启用装备继承系统', '允许玩家消耗指定材料进行装备打造继承。', ei.enabled)}
      <div class="grid-eq-2" style="margin-top:8px;">
        <div class="field"><label class="field-label">继承消耗材料 ID（90实配：2675334）</label><input id="inpInhMat" type="number" value="${ei.materialId}" /></div>
        <div class="field"><label class="field-label">单次消耗数量</label><input id="inpInhCnt" type="number" value="${ei.materialCount}" /></div>
      </div>
      <hr style="border:0;border-top:1px solid var(--border);margin:12px 0;" />
      ${toggleHtml('swEnchFee', '启用附魔师升级经验金币收费（90实配）', '附魔师每增加 1 点熟练度扣除设定金币（上限 1195 点，每点 28,117 金币）。', ef.enabled)}
      <div class="grid-eq-2" style="margin-top:8px;">
        <div class="field"><label class="field-label">每点经验金币消耗</label><input id="inpEnchGold" type="number" value="${ef.goldPerExp}" /></div>
        <div class="field"><label class="field-label">收费经验上限</label><input id="inpEnchMax" type="number" value="${ef.maxExp}" /></div>
      </div>
      <hr style="border:0;border-top:1px solid var(--border);margin:12px 0;" />
      ${toggleHtml('swEmblemExt', '启用装扮徽章提取器（10009990）', '开启后可在服务端无损提取时装镶嵌的徽章（90实配）。', ex.enabled)}
      <div style="margin-top:12px;display:flex;justify-content:flex-end;"><button class="btn btn-primary" id="btnSaveInherit">保存全部设置</button></div>
    `;
    document.getElementById('btnSaveInherit').onclick = async () => {
      cfg.equipmentInheritance = { enabled: document.getElementById('swInheritOn').checked, materialId: Number(document.getElementById('inpInhMat').value) || 2675334, materialCount: Number(document.getElementById('inpInhCnt').value) || 1 };
      cfg.enchanterFee = { enabled: document.getElementById('swEnchFee').checked, goldPerExp: Number(document.getElementById('inpEnchGold').value) || 28117, maxExp: Number(document.getElementById('inpEnchMax').value) || 1195 };
      cfg.emblemExtractor = { enabled: document.getElementById('swEmblemExt').checked, extractorItemId: ex.extractorItemId || 10009990 };
      await saveOpsRules(gm, cfg);
    };
    return;
  }

  // 15. 特权卡（1:1 复刻截图 #5！）
  if (sub === 'privilege') {
    const pc = cfg.privilegeCard;
    pc.dailyRewards = pc.dailyRewards || [{ itemId: 2683400, quantity: 5 }, { itemId: 2682582, quantity: 30 }, { itemId: 3326, quantity: 100 }, { itemId: 15, quantity: 5 }, { itemId: 1, quantity: 10 }];
    const privListRes = await gm.api('/api/admin/privilege');
    const privAccts = privListRes?.accounts || [];
    pane.innerHTML = `
      <div class="card-head">
        <div><div class="card-title">特权卡</div><div class="card-hint">角色绑定 / 账号共享 · 每日道具最多 18 种</div></div>
      </div>
      <div class="info-banner">
        <strong>账号共享，每日限一个角色领取</strong><br/>
        可通过「CDK 与口令码」为兑换账号自动开通/续期特权卡天数，也可在下方白名单手动开通。每日早上 6 点刷新；玩家在游戏内输入 <code>/特权</code> 即可领取今日奖励（道具走系统邮件，点券/代币券入原生账号钱包）。地下城金币/深渊史诗/独立掉落被动加成由服务端实时生效。
      </div>
      ${toggleHtml('swPrivEnabled', '启用特权卡权益', '关闭后暂停加成与领取；有效期仍正常计时。', pc.enabled)}
      <div class="field" style="margin-top:10px;">
        <label class="field-label">权益范围</label>
        <select id="selPrivScope">
          <option value="shared" ${pc.accountShared ? 'selected' : ''}>账号共享</option>
          <option value="char" ${!pc.accountShared ? 'selected' : ''}>角色绑定</option>
        </select>
      </div>
      <div class="grid-eq-3">
        <div class="field"><label class="field-label">金币掉落数量加成 (%)</label><input id="inpPrivGoldPct" type="number" min="0" max="1000" value="${pc.goldDropPercent}" /></div>
        <div class="field"><label class="field-label">深渊史诗概率加成 (%)</label><input id="inpPrivEpicPct" type="number" min="0" max="1000" value="${pc.hellEpicPercent}" /></div>
        <div class="field"><label class="field-label">独立掉落概率加成 (%)</label><input id="inpPrivIndPct" type="number" min="0" max="1000" value="${pc.independentDropPercent}" /></div>
        <div class="field"><label class="field-label">每日金币</label><input id="inpPrivDailyGold" type="number" min="0" value="${pc.dailyGold}" /></div>
        <div class="field"><label class="field-label">每日点券</label><input id="inpPrivDailyCera" type="number" min="0" value="${pc.dailyCera}" /></div>
        <div class="field"><label class="field-label">每日代币券</label><input id="inpPrivDailyTok" type="number" min="0" value="${pc.dailyTokens}" /></div>
      </div>
      <div style="font-size:11.5px;color:var(--text-dim);margin-bottom:12px;">加成为额外百分比：20 表示增加 20%。金币调整怪物掉落金额；史诗调整深渊史诗概率；独立掉落只调整概率，不增加次数。保存仅影响后续加成及尚未领取的奖励。</div>

      <div class="card-head">
        <div class="card-title">每日道具 (${pc.dailyRewards.length}/18)</div>
        <button class="btn btn-sm btn-primary" id="btnAddPrivItem" ${pc.dailyRewards.length >= 18 ? 'disabled' : ''}>添加道具</button>
      </div>
      <div class="table-wrap" style="margin-bottom:12px;">
        <table>
          <thead><tr><th>道具</th><th style="width:120px;">数量</th><th style="width:185px;">顺序与移除</th></tr></thead>
          <tbody>
            ${pc.dailyRewards.map((r, i) => `
              <tr>
                <td>
                  <div style="display:flex;align-items:center;gap:8px;">
                    <img class="item-icon" src="/api/admin/catalog/icon/${r.itemId}" onerror="this.style.visibility='hidden'" />
                    <div>
                      <div style="font-weight:600;">${gm.esc(r.name || '道具 #' + r.itemId)}</div>
                      <div class="item-id">ID ${r.itemId}</div>
                    </div>
                  </div>
                </td>
                <td><input type="number" min="1" max="99999" value="${r.quantity}" data-pr-qty="${i}" /></td>
                <td>
                  <button class="btn btn-sm" data-pr-up="${i}" ${i === 0 ? 'disabled' : ''}>上移</button>
                  <button class="btn btn-sm" data-pr-dn="${i}" ${i === pc.dailyRewards.length - 1 ? 'disabled' : ''}>下移</button>
                  <button class="btn btn-sm btn-danger" data-pr-rm="${i}">移除</button>
                </td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>
      <div style="display:flex;justify-content:flex-start;margin-bottom:18px;">
        <button class="btn btn-primary" id="btnSavePrivCfg">保存特权卡配置</button>
      </div>

      <hr style="border:0;border-top:1px solid var(--border);margin-bottom:12px;" />
      <div class="card-head">
        <div class="card-title">已开通特权卡账号白名单 (${privAccts.length})</div>
        <div class="form-row">
          <input id="inpGrantPrivAcct" type="text" placeholder="账号名" style="width:140px;" />
          <input id="inpGrantPrivDays" type="number" placeholder="天数(留空永久)" style="width:120px;" />
          <button class="btn btn-sm btn-success" id="btnGrantPrivAcct">开通/续期</button>
        </div>
      </div>
      <div class="table-wrap" style="max-height:180px;">
        <table>
          <thead><tr><th>账号</th><th>到期时间</th><th>来源备注</th><th>操作</th></tr></thead>
          <tbody>
            ${privAccts.length === 0 ? `<tr><td colspan="4" style="text-align:center;color:var(--text-dim);padding:14px;">暂无已开通特权卡的账号</td></tr>` :
              privAccts.map(a => `
                <tr>
                  <td><strong>${gm.esc(a.account)}</strong></td>
                  <td>${a.expiresAt ? gm.fmtTime(a.expiresAt) : '<span class="badge badge-online">永久有效</span>'}</td>
                  <td>${gm.esc(a.note || '-')}</td>
                  <td><button class="btn btn-sm btn-danger" data-rev-priv="${gm.esc(a.account)}">撤销</button></td>
                </tr>
              `).join('')}
          </tbody>
        </table>
      </div>
    `;
    pane.querySelectorAll('[data-pr-qty]').forEach(inp => { inp.onchange = () => { pc.dailyRewards[Number(inp.dataset.prQty)].quantity = Math.max(1, Number(inp.value) || 1); }; });
    pane.querySelectorAll('[data-pr-up]').forEach(b => { b.onclick = () => { const i = Number(b.dataset.prUp); [pc.dailyRewards[i - 1], pc.dailyRewards[i]] = [pc.dailyRewards[i], pc.dailyRewards[i - 1]]; renderSingleSettingsPanel(pane, sub, gm); }; });
    pane.querySelectorAll('[data-pr-dn]').forEach(b => { b.onclick = () => { const i = Number(b.dataset.prDn); [pc.dailyRewards[i + 1], pc.dailyRewards[i]] = [pc.dailyRewards[i], pc.dailyRewards[i + 1]]; renderSingleSettingsPanel(pane, sub, gm); }; });
    pane.querySelectorAll('[data-pr-rm]').forEach(b => { b.onclick = () => { pc.dailyRewards.splice(Number(b.dataset.prRm), 1); renderSingleSettingsPanel(pane, sub, gm); }; });
    document.getElementById('btnAddPrivItem').onclick = () => {
      gm.openItemPickerModal(item => {
        if (pc.dailyRewards.length >= 18) return gm.toast('最多 18 种每日道具', false);
        pc.dailyRewards.push({ itemId: item.id, quantity: 1, name: item.name });
        renderSingleSettingsPanel(pane, sub, gm);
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
      if (r?.ok) { gm.toast(`已为 ${acct} 开通特权卡并同步至游戏服务端`, true); renderSingleSettingsPanel(pane, sub, gm); }
    };
    pane.querySelectorAll('[data-rev-priv]').forEach(b => {
      b.onclick = async () => {
        if (!confirm(`确认撤销 ${b.dataset.revPriv} 的特权卡？`)) return;
        await gm.api('/api/admin/privilege/revoke', { method: 'POST', body: JSON.stringify({ account: b.dataset.revPriv }) });
        gm.toast('已撤销特权卡', true);
        renderSingleSettingsPanel(pane, sub, gm);
      };
    });
    return;
  }

  // 16. 全服删档（自动先热备 + 强二次确认）
  if (sub === 'wipe') {
    pane.innerHTML = `
      <div class="card-head"><div class="card-title" style="color:#f87171;">全服删档（高危操作）</div></div>
      <div class="warn-banner">
        <strong>警告：此操作将清空全部玩家账号、角色、装备、背包、金币与公会数据！</strong><br/>
        为防止误操作，执行前系统将<strong>自动对 game.db 与 ops.db 执行完整 SQLite 热备</strong>，然后将原 game.db 归档改名并重启全新空库。
      </div>
      <div class="field" style="max-width:340px;">
        <label class="field-label">请输入精确确认口令：<code>确认删档</code></label>
        <input id="inpWipePhrase" type="text" placeholder="确认删档" />
      </div>
      <button class="btn btn-danger" id="btnExecWipe">🔥 先热备再执行全服删档</button>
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
