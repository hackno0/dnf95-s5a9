(() => {
  'use strict';

  const PAGE_TITLES = {
    overview: '运维总览',
    processes: '服务进程',
    updates: '服务端更新',
    pvf: 'PVF 加密与更新',
    launcher: '登录器发布',
    backups: '备份与还原',
    diagnostics: '诊断与日志',
    security: '连接与安全'
  };

  const state = {
    page: 'overview',
    authed: false,
    telemetrySamples: [],
    lastOverview: null,
    pvfActive: null,
    pollTimer: null,
    launcherPoll: null,
    restorePoll: null
  };

  const $ = id => document.getElementById(id);
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

  function fmtBytes(n) {
    n = Number(n || 0);
    if (n >= 1073741824) return (n / 1073741824).toFixed(2) + ' GiB';
    if (n >= 1048576) return (n / 1048576).toFixed(1) + ' MiB';
    if (n >= 1024) return (n / 1024).toFixed(1) + ' KiB';
    return n + ' B';
  }
  function fmtRate(bps) {
    bps = Number(bps || 0);
    if (bps >= 1048576) return (bps / 1048576).toFixed(2) + ' MiB/s';
    return (bps / 1024).toFixed(1) + ' KiB/s';
  }
  function fmtTime(val) {
    if (!val) return '--';
    const d = typeof val === 'number' ? new Date(val > 1e12 ? val : val * 1000) : new Date(val);
    if (isNaN(d.getTime())) return String(val);
    const pad = x => String(x).padStart(2, '0');
    return `${d.getFullYear()}/${pad(d.getMonth() + 1)}/${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
  }
  function fmtClock(ms) {
    const d = new Date(ms);
    const pad = x => String(x).padStart(2, '0');
    return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
  }

  let toastTimer = null;
  function toast(msg, isErr = false) {
    const el = $('toast');
    el.textContent = msg;
    el.className = 'toast show' + (isErr ? ' err' : '');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('show'), 3600);
  }

  function openModal(title, bodyHtml, footHtml = '<button class="btn" id="mOk">关闭</button>', wide = false) {
    $('modalTitle').textContent = title;
    $('modalBody').innerHTML = bodyHtml;
    $('modalFoot').innerHTML = footHtml;
    $('modalCard').className = 'modal-card' + (wide ? ' wide' : '');
    $('modalMask').classList.add('show');
    const ok = $('mOk');
    if (ok) ok.onclick = closeModal;
  }
  function closeModal() { $('modalMask').classList.remove('show'); }
  $('modalClose').onclick = closeModal;
  $('modalMask').addEventListener('click', e => { if (e.target === $('modalMask')) closeModal(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') closeModal(); });

  function getAuthHeaders() {
    const tok = localStorage.getItem('ops_console_token') || '';
    return tok ? { Authorization: 'Bearer ' + tok } : {};
  }

  async function api(url, opts = {}) {
    const headers = Object.assign({ 'Content-Type': 'application/json' }, getAuthHeaders(), opts.headers || {});
    if (opts.body instanceof FormData) delete headers['Content-Type'];
    const resp = await fetch(url, {
      method: opts.method || 'GET',
      headers,
      credentials: 'same-origin',
      body: opts.body && !(opts.body instanceof FormData) ? JSON.stringify(opts.body) : opts.body
    });
    if (resp.status === 401) {
      showLogin();
      throw new Error('会话已过期，请重新登录');
    }
    const text = await resp.text();
    let json = {};
    try { json = text ? JSON.parse(text) : {}; } catch { json = { ok: resp.ok, raw: text }; }
    if (!resp.ok || json.ok === false) {
      throw new Error(json.error || json.message || `请求失败 (${resp.status})`);
    }
    return json;
  }

  function uploadFileWithProgress(url, file, extraFields, onProgress) {
    return new Promise((resolve, reject) => {
      const fd = new FormData();
      fd.append('file', file);
      for (const [k, v] of Object.entries(extraFields || {})) fd.append(k, v);
      const xhr = new XMLHttpRequest();
      xhr.open('POST', url, true);
      xhr.withCredentials = true;
      const tok = localStorage.getItem('ops_console_token');
      if (tok) xhr.setRequestHeader('Authorization', 'Bearer ' + tok);
      xhr.upload.onprogress = e => {
        if (e.lengthComputable && onProgress) onProgress(Math.round(e.loaded * 100 / e.total), e.loaded, e.total);
      };
      xhr.onload = () => {
        try {
          const j = JSON.parse(xhr.responseText || '{}');
          if (xhr.status >= 200 && xhr.status < 300 && j.ok !== false) resolve(j);
          else reject(new Error(j.error || j.message || `上传失败 (${xhr.status})`));
        } catch {
          reject(new Error(`上传失败 (${xhr.status})`));
        }
      };
      xhr.onerror = () => reject(new Error('网络中断，上传失败'));
      xhr.send(fd);
    });
  }

  function downloadUrl(url) {
    const tok = localStorage.getItem('ops_console_token');
    if (!tok) { window.location.href = url; return; }
    // Cookie ops_session is already set on login; fetch blob with Authorization fallback for safety
    fetch(url, { headers: getAuthHeaders(), credentials: 'same-origin' })
      .then(async r => {
        if (!r.ok) throw new Error(`下载失败 (${r.status})`);
        const disp = r.headers.get('Content-Disposition') || '';
        const m = /filename\*?=(?:UTF-8'')?["']?([^"';]+)/i.exec(disp);
        const name = m ? decodeURIComponent(m[1]) : url.split('/').pop();
        const blob = await r.blob();
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = name || 'download.zip';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(a.href), 5000);
      })
      .catch(err => toast(err.message, true));
  }

  /* ================= LOGIN ================= */
  function showLogin() {
    state.authed = false;
    $('loginOverlay').classList.add('show');
    $('loginErr').textContent = '';
  }
  function hideLogin() {
    state.authed = true;
    $('loginOverlay').classList.remove('show');
  }

  document.querySelectorAll('.login-tab').forEach(btn => {
    btn.onclick = () => {
      document.querySelectorAll('.login-tab').forEach(b => b.classList.toggle('active', b === btn));
      const mode = btn.dataset.lmode;
      $('loginPwdPane').style.display = mode === 'pwd' ? '' : 'none';
      $('loginPairPane').style.display = mode === 'pair' ? '' : 'none';
      $('loginErr').textContent = '';
    };
  });

  async function doLogin() {
    $('loginErr').textContent = '';
    try {
      const res = await fetch('/api/admin/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'same-origin',
        body: JSON.stringify({ username: $('lUser').value.trim(), password: $('lPwd').value })
      });
      const j = await res.json();
      if (!res.ok || !j.ok) throw new Error(j.error || '登录失败');
      if (j.token) localStorage.setItem('ops_console_token', j.token);
      hideLogin();
      toast('已连接 DNF95 管理中心');
      await loadCurrentPage();
    } catch (err) {
      $('loginErr').textContent = err.message;
    }
  }
  async function doPairLogin() {
    $('loginErr').textContent = '';
    try {
      const res = await fetch('/api/admin/pair-login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'same-origin',
        body: JSON.stringify({ pairingCode: $('lPairCode').value.trim() })
      });
      const j = await res.json();
      if (!res.ok || !j.ok) throw new Error(j.error || '配对失败');
      if (j.token) localStorage.setItem('ops_console_token', j.token);
      hideLogin();
      toast('配对成功，已连接管理中心');
      await loadCurrentPage();
    } catch (err) {
      $('loginErr').textContent = err.message;
    }
  }
  $('btnDoLogin').onclick = doLogin;
  $('lPwd').addEventListener('keydown', e => { if (e.key === 'Enter') doLogin(); });
  $('btnDoPairLogin').onclick = doPairLogin;
  $('lPairCode').addEventListener('keydown', e => { if (e.key === 'Enter') doPairLogin(); });

  $('btnLogout').onclick = async () => {
    try { await fetch('/api/admin/logout', { method: 'POST', credentials: 'same-origin' }); } catch {}
    localStorage.removeItem('ops_console_token');
    showLogin();
    toast('已断开运维会话');
  };

  /* ================= NAVIGATION ================= */
  function switchPage(page) {
    if (!PAGE_TITLES[page]) return;
    state.page = page;
    $('crumbTitle').textContent = PAGE_TITLES[page];
    document.querySelectorAll('.nav-btn[data-page]').forEach(b => b.classList.toggle('active', b.dataset.page === page));
    document.querySelectorAll('.page').forEach(p => p.classList.toggle('active', p.id === 'page-' + page));
    loadCurrentPage();
  }
  document.querySelectorAll('.nav-btn[data-page]').forEach(b => b.onclick = () => switchPage(b.dataset.page));
  document.querySelectorAll('[data-jump]').forEach(b => b.onclick = () => switchPage(b.dataset.jump));
  $('btnGlobalRefresh').onclick = () => loadCurrentPage(true);

  async function loadCurrentPage(showTip = false) {
    if (!state.authed) return;
    try {
      switch (state.page) {
        case 'overview': await loadOverview(); break;
        case 'processes': await loadProcesses(); break;
        case 'updates': await loadUpdates(); break;
        case 'pvf': await loadPvfRelease(); break;
        case 'launcher': await loadLauncherRelease(); break;
        case 'backups': await loadBackups(); break;
        case 'diagnostics': await loadDiagnostics(); break;
        case 'security': await loadSecurity(); break;
      }
      if (showTip) toast('数据已刷新');
    } catch (err) {
      if (state.authed) toast(err.message, true);
    }
  }

  /* ================= EMERGENCY STOP ================= */
  $('btnEmergencyStop').onclick = () => {
    openModal('紧急停服确认', `
      <div class="banner warn">
        即将<strong>强制结束当前服务器全部游戏进程（DfoServer）</strong>。<br/>
        在线玩家将立即断开连接，未落盘缓存可能丢失；管理中心自身不受影响。日常维护建议优先使用「服务进程 → 安全停服」。
      </div>
      <div class="field">
        <label>输入 <code>STOP</code> 确认执行紧急停服</label>
        <input class="input mono" id="mEmergConfirm" placeholder="STOP" />
      </div>
    `, `
      <button class="btn" id="mCancelE">取消</button>
      <button class="btn btn-danger" id="mConfirmE">确认强制停服</button>
    `);
    $('mCancelE').onclick = closeModal;
    $('mConfirmE').onclick = async () => {
      if ($('mEmergConfirm').value.trim().toUpperCase() !== 'STOP')
        return toast('请输入 STOP 以确认紧急停服', true);
      try {
        const res = await api('/api/admin/console/emergency-stop', { method: 'POST' });
        closeModal();
        toast(res.message || '已执行紧急停服');
        await loadCurrentPage();
      } catch (err) { toast(err.message, true); }
    };
  };

  /* ================= PAGE 1: OVERVIEW + TELEMETRY CHART ================= */
  async function loadOverview() {
    const d = await api('/api/admin/console/overview');
    state.lastOverview = d;
    state.telemetrySamples = d.telemetry?.samples || [];

    const stMap = { ready: ['运行就绪', 'ready'], loading: ['资源加载中…', 'loading'], stopped: ['已停止', 'stopped'] };
    const [stLabel, stCls] = stMap[d.serverState] || ['未知', 'stopped'];
    $('topStatusPill').className = 'live-pill ' + stCls;
    $('topStatusText').textContent = `${stLabel} · ${d.onlinePlayers} 人在线`;
    $('topInstanceChip').textContent = `实例: ${d.instanceId}`;
    $('sbInstance').textContent = `服主管理员 · ${d.instanceId}`;

    $('kpiServerState').textContent = stLabel;
    $('kpiServerState').style.color = stCls === 'ready' ? 'var(--emerald)' : (stCls === 'loading' ? 'var(--amber)' : 'var(--rose)');
    $('kpiRefreshedAt').textContent = `最近刷新 ${d.refreshedAt}`;
    $('kpiOnline').textContent = d.onlinePlayers;
    $('kpiDbState').textContent = d.database?.ok ? '连接正常' : '未初始化';
    $('kpiDbSub').textContent = `game.db ${fmtBytes(d.database?.gameDbBytes)} · ops.db ${fmtBytes(d.database?.opsDbBytes)}`;
    $('kpiLicense').textContent = d.license?.edition || 'v50';
    $('kpiLicenseSub').textContent = `最近验证 ${d.license?.verifiedAt || '--'}`;

    const lat = d.telemetry?.latest || {};
    $('telCpu').textContent = `${Number(lat.cpuPercent || 0).toFixed(1)}%`;
    $('telMem').textContent = `${Number(lat.memPercent || 0).toFixed(1)}%`;
    $('telMemSub').textContent = `可用 ${fmtBytes(lat.memAvailableBytes)} / ${fmtBytes(lat.memTotalBytes)}`;
    $('telDisk').textContent = fmtBytes(lat.diskAvailableBytes);
    $('telDiskSub').textContent = `可用 / 共 ${fmtBytes(lat.diskTotalBytes)}`;
    $('telNetRx').textContent = fmtRate(lat.netRxBytesPerSec);
    $('telNetTx').textContent = `发送 ${fmtRate(lat.netTxBytesPerSec)}`;

    drawTelemetryChart();

    const h = d.health || {};
    const allPortsOk = h.channelPortOpen && h.gamePortOpen && h.gmPortOpen;
    $('healthHeadline').style.color = allPortsOk ? 'var(--emerald)' : 'var(--amber)';
    $('healthHeadline').textContent =
      `SQLite WAL 就绪 · 管理口 ${h.gmWebPort} ${h.gmPortOpen ? '开放' : '关闭'}，频道口 ${h.channelPort} ${h.channelPortOpen ? '开放' : '关闭'}，游戏口 ${h.gamePort} ${h.gamePortOpen ? '开放' : '关闭'}（${stLabel}）`;
    $('healthDir').textContent = h.instanceDir || '--';
    $('healthPorts').textContent = `${h.channelPort} / ${h.gamePort} / ${h.gmWebPort}`;
    $('healthListen').textContent = `${h.opsListenUrl} (PID ${h.opsPid})`;
    $('healthProc').textContent = d.dfoPid ? `PID ${d.dfoPid} · ${fmtBytes(d.dfoMemoryBytes)}` : '未运行';

    const att = d.attention || {};
    $('attFailedMails').textContent = att.failedMails ?? 0;
    $('attFailedMails').style.color = (att.failedMails || 0) > 0 ? 'var(--rose)' : 'var(--emerald)';
    $('attCdks').textContent = `${att.activeCdks ?? 0} / ${att.totalCdks ?? 0}`;
    $('attPairing').innerHTML = att.pairingEnabled
      ? '<span class="badge ok">已开启</span>'
      : '<span class="badge muted">已关闭</span>';

    renderUpdateTable('ovUpdateRows', (d.recentUpdates || []).slice(0, 6));
  }

  function renderUpdateTable(tbodyId, rows) {
    const el = $(tbodyId);
    if (!rows.length) {
      el.innerHTML = '<tr><td colspan="5" style="color:var(--text-3);text-align:center">暂无更新任务记录</td></tr>';
      return;
    }
    const kindMap = { server: '服务端', pvf: '服主PVF', 'pvf-release': '玩家PVF', launcher: '登录器' };
    el.innerHTML = rows.map(r => `
      <tr>
        <td class="mono">${esc(fmtTime(r.createdAt))}</td>
        <td class="mono" style="color:var(--gold-100)">${esc(r.targetVersion)}</td>
        <td><span class="badge muted">${esc(kindMap[r.kind] || r.kind)}</span></td>
        <td><span class="badge ${r.ok ? 'ok' : 'err'}">${r.ok ? '更新成功' : '更新失败'}</span></td>
        <td style="color:var(--text-2)">${esc(r.detail)}</td>
      </tr>
    `).join('');
  }

  /* High-DPI Smooth Dual-Line Telemetry Canvas */
  function drawTelemetryChart(hoverIdx = -1) {
    const canvas = $('telemetryCanvas');
    if (!canvas) return;
    const rect = canvas.getBoundingClientRect();
    if (rect.width < 40 || rect.height < 40) return;
    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(rect.width * dpr);
    canvas.height = Math.round(rect.height * dpr);
    const ctx = canvas.getContext('2d');
    ctx.scale(dpr, dpr);

    const w = rect.width, h = rect.height;
    const padL = 36, padR = 14, padT = 22, padB = 24;
    const gw = w - padL - padR, gh = h - padT - padB;
    ctx.clearRect(0, 0, w, h);

    // Grid lines
    ctx.font = '11px Consolas, monospace';
    ctx.textAlign = 'right';
    ctx.textBaseline = 'middle';
    for (let pct = 0; pct <= 100; pct += 25) {
      const y = padT + gh * (1 - pct / 100);
      ctx.strokeStyle = 'rgba(255,255,255,0.065)';
      ctx.setLineDash(pct === 0 ? [] : [4, 4]);
      ctx.beginPath(); ctx.moveTo(padL, y); ctx.lineTo(w - padR, y); ctx.stroke();
      ctx.fillStyle = '#6c7891';
      ctx.fillText(String(pct), padL - 7, y);
    }
    ctx.setLineDash([]);

    const samples = state.telemetrySamples;
    if (!samples.length) return;
    const n = samples.length;
    const xOf = i => n === 1 ? padL + gw / 2 : padL + (gw * i) / (n - 1);
    const yOf = v => padT + gh * (1 - Math.max(0, Math.min(100, v)) / 100);

    function drawSeries(key, stroke, fillTop, fillBot) {
      ctx.beginPath();
      samples.forEach((s, i) => {
        const x = xOf(i), y = yOf(s[key] || 0);
        if (i === 0) ctx.moveTo(x, y);
        else {
          const px = xOf(i - 1), py = yOf(samples[i - 1][key] || 0);
          const cx = (px + x) / 2;
          ctx.bezierCurveTo(cx, py, cx, y, x, y);
        }
      });
      ctx.strokeStyle = stroke;
      ctx.lineWidth = 2;
      ctx.stroke();

      // Area gradient
      ctx.lineTo(xOf(n - 1), padT + gh);
      ctx.lineTo(xOf(0), padT + gh);
      ctx.closePath();
      const grad = ctx.createLinearGradient(0, padT, 0, padT + gh);
      grad.addColorStop(0, fillTop);
      grad.addColorStop(1, fillBot);
      ctx.fillStyle = grad;
      ctx.fill();
    }

    drawSeries('memPercent', '#2dd4bf', 'rgba(45, 212, 191, 0.20)', 'rgba(45, 212, 191, 0.00)');
    drawSeries('cpuPercent', '#dfb86c', 'rgba(223, 184, 108, 0.24)', 'rgba(223, 184, 108, 0.00)');

    // X-axis edge timestamps
    ctx.fillStyle = '#6c7891';
    ctx.textBaseline = 'top';
    ctx.textAlign = 'left';
    ctx.fillText(fmtClock(samples[0].timestampMs), padL, padT + gh + 6);
    if (n > 1) {
      ctx.textAlign = 'right';
      ctx.fillText(fmtClock(samples[n - 1].timestampMs), w - padR, padT + gh + 6);
    }

    if (hoverIdx >= 0 && hoverIdx < n) {
      const hx = xOf(hoverIdx);
      const s = samples[hoverIdx];
      ctx.strokeStyle = 'rgba(223, 184, 108, 0.45)';
      ctx.setLineDash([3, 3]);
      ctx.beginPath(); ctx.moveTo(hx, padT); ctx.lineTo(hx, padT + gh); ctx.stroke();
      ctx.setLineDash([]);
      [
        [yOf(s.cpuPercent), '#dfb86c'],
        [yOf(s.memPercent), '#2dd4bf']
      ].forEach(([py, col]) => {
        ctx.beginPath(); ctx.arc(hx, py, 4, 0, Math.PI * 2);
        ctx.fillStyle = col; ctx.fill();
        ctx.strokeStyle = '#080a0f'; ctx.lineWidth = 1.5; ctx.stroke();
      });
    }
  }

  const telCanvas = $('telemetryCanvas');
  telCanvas.addEventListener('mousemove', e => {
    const samples = state.telemetrySamples;
    if (!samples.length) return;
    const rect = telCanvas.getBoundingClientRect();
    const rx = e.clientX - rect.left;
    const frac = Math.max(0, Math.min(1, (rx - 36) / Math.max(1, rect.width - 50)));
    const idx = Math.round(frac * (samples.length - 1));
    drawTelemetryChart(idx);
    const s = samples[idx];
    const tip = $('chartTip');
    tip.style.display = 'block';
    tip.innerHTML = `<div style="color:var(--text-3)">${fmtClock(s.timestampMs)}</div><div>CPU: <strong style="color:var(--gold-100)">${s.cpuPercent.toFixed(1)}%</strong></div><div>内存: <strong style="color:var(--teal)">${s.memPercent.toFixed(1)}%</strong></div>`;
    tip.style.left = Math.min(rect.width - 135, Math.max(40, rx + 12)) + 'px';
    tip.style.top = '18px';
  });
  telCanvas.addEventListener('mouseleave', () => {
    $('chartTip').style.display = 'none';
    drawTelemetryChart(-1);
  });
  window.addEventListener('resize', () => { if (state.page === 'overview') drawTelemetryChart(); });
  $('btnOvRefresh').onclick = loadOverview;
  $('btnHealthRefresh').onclick = loadOverview;

  /* ================= PAGE 2: PROCESSES & MASTER PVF ================= */
  async function loadProcesses() {
    const d = await api('/api/admin/console/overview');
    const pvf = d.pvf || {};
    $('pvfExistsBadge').className = 'badge ' + (pvf.exists ? 'ok' : 'err');
    $('pvfExistsBadge').textContent = pvf.exists ? `已提供 · ${fmtBytes(pvf.bytes)}` : '未找到 PVF';
    $('pvfPathVal').textContent = pvf.path || '--';
    $('pvfSizeVal').textContent = pvf.exists ? `${fmtBytes(pvf.bytes)} (${pvf.bytes.toLocaleString()} B)` : '--';
    $('pvfShaVal').textContent = pvf.sha256 || '--';
    $('pvfMtimeVal').textContent = fmtTime(pvf.modifiedAt);

    const stMap = { ready: ['运行就绪', 'ok'], loading: ['资源加载中…', 'warn'], stopped: ['已停止', 'err'] };
    const [label, cls] = stMap[d.serverState] || ['未知', 'muted'];
    $('procStateBadge').className = 'badge ' + cls;
    $('procStateBadge').textContent = label;
    $('procExePath').textContent = d.process?.executable || '--';
    const h = d.health || {};
    $('procDetailLine').textContent =
      `管理口 ${h.gmWebPort} ${h.gmPortOpen ? '开放' : '关闭'} · 频道口 ${h.channelPort} ${h.channelPortOpen ? '开放' : '关闭'} · 游戏口 ${h.gamePort} ${h.gamePortOpen ? '开放' : '关闭'}` +
      (d.dfoPid ? ` · PID ${d.dfoPid} (${fmtBytes(d.dfoMemoryBytes)})` : '');
  }

  $('btnRefreshPvf').onclick = async () => { await loadProcesses(); toast('已刷新 PVF 与进程状态'); };
  $('btnReplacePvf').onclick = () => $('inpPvfFile').click();
  $('inpPvfFile').onchange = async e => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;
    $('pvfUploadBar').classList.add('show');
    $('pvfUploadText').textContent = `正在上传并校验 ${file.name}…`;
    $('pvfUploadPct').textContent = '0%';
    $('pvfUploadFill').style.width = '0%';
    try {
      const res = await uploadFileWithProgress('/api/admin/console/pvf-replace', file, {}, pct => {
        $('pvfUploadPct').textContent = pct + '%';
        $('pvfUploadFill').style.width = pct + '%';
        if (pct >= 100) $('pvfUploadText').textContent = '上传完成，正在备份原 PVF 并刷新 6 路清单…';
      });
      toast(res.message || 'PVF 替换成功');
      await loadProcesses();
    } catch (err) {
      toast(err.message, true);
    } finally {
      setTimeout(() => $('pvfUploadBar').classList.remove('show'), 1200);
    }
  };

  $('btnProcStart').onclick = async () => {
    try {
      const res = await api('/api/admin/process/start', { method: 'POST', body: {} });
      toast(res.message || '已启动游戏服务端');
      setTimeout(loadProcesses, 1000);
    } catch (err) { toast(err.message, true); }
  };
  $('btnProcStop').onclick = () => {
    openModal('安全停服确认', '将写入 <code>stop.request</code> 通知 DfoServer 落盘所有在线玩家存档后安全退出，确认执行？', `
      <button class="btn" id="mCStop">取消</button>
      <button class="btn btn-danger" id="mDoStop">确认安全停服</button>
    `);
    $('mCStop').onclick = closeModal;
    $('mDoStop').onclick = async () => {
      closeModal();
      try {
        const res = await api('/api/admin/process/stop', { method: 'POST', body: {} });
        toast(res.message || '已安全停服');
        await loadProcesses();
      } catch (err) { toast(err.message, true); }
    };
  };
  $('btnProcRestart').onclick = async () => {
    try {
      const res = await api('/api/admin/process/restart', { method: 'POST', body: {} });
      toast(res.message || '正在平滑重启游戏服务端…');
      setTimeout(loadProcesses, 1500);
    } catch (err) { toast(err.message, true); }
  };

  /* ================= PAGE 3: SERVER UPDATES ================= */
  async function loadUpdates() {
    const res = await api('/api/admin/console/update-tasks?limit=80');
    $('updCurVerBadge').textContent = `当前版本 ${res.version || 'v50'} · ${res.clientVersion || ''}`;
    renderUpdateTable('allUpdateRows', res.tasks || []);
  }
  $('btnRefreshTasks').onclick = loadUpdates;
  $('btnUploadSrvUpdate').onclick = () => $('inpUpdArchive').click();
  $('inpUpdArchive').onchange = async e => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;
    $('srvUpdBar').classList.add('show');
    $('srvUpdText').textContent = `正在上传更新包 ${file.name}…`;
    try {
      const res = await uploadFileWithProgress('/api/admin/console/server-update/upload', file, {
        targetVersion: $('inpUpdVersion').value.trim()
      }, pct => {
        $('srvUpdPct').textContent = pct + '%';
        $('srvUpdFill').style.width = pct + '%';
        if (pct >= 100) $('srvUpdText').textContent = '上传完成，正在安全停服、备份旧程序并部署新版本…';
      });
      toast(res.message || '服务端更新成功');
      await loadUpdates();
    } catch (err) {
      toast(err.message, true);
    } finally {
      setTimeout(() => $('srvUpdBar').classList.remove('show'), 1500);
    }
  };

  /* ================= PAGE 4: PVF PACKAGING & RELEASE ================= */
  function fillPvfDraftUi(d, hasZip) {
    $('inpPvfSrc').value = d.sourcePvfPath || '';
    $('inpPvfOut').value = d.outputPvfPath || '';
    $('draftZipPath').textContent = d.outputZipPath || '--';
    $('draftPvfSha').textContent = d.pvfSha256 || '尚未打包计算';
    $('inpPvfVer').value = d.version || '';
    $('inpPvfUrl').value = d.updateDirectUrl || '';
    $('inpFullClientUrl').value = d.fullClientUrl || '';
    $('chkPvfEnabled').checked = !!d.enabled;
    $('btnDownloadPvfZip').style.display = hasZip ? '' : 'none';
  }

  async function loadPvfRelease() {
    const res = await api('/api/admin/console/pvf-release');
    state.pvfActive = res.active;
    fillPvfDraftUi(res.draft || {}, !!res.hasGeneratedZip);
    if (res.active) {
      const a = res.active;
      $('activePvfBox').className = '';
      $('activePvfBox').innerHTML = `
        <div class="kv-grid">
          <div class="kv-row"><span class="k">生效版本号</span><span class="v mono" style="color:var(--gold-100)">${esc(a.version)} · ${a.enabled ? '已启用' : '已停用'}</span></div>
          <div class="kv-row"><span class="k">发布时间</span><span class="v mono">${esc(fmtTime(a.updatedAt))}</span></div>
          <div class="kv-row"><span class="k">更新直链</span><span class="v mono" style="font-size:11.5px">${esc(a.updateDirectUrl || '内置 6 路高速直连 (/api/public/update/files/Script.pvf)')}</span></div>
          <div class="kv-row"><span class="k">完整客户端直链</span><span class="v mono" style="font-size:11.5px">${esc(a.fullClientUrl || '未配置')}</span></div>
          <div class="kv-row" style="grid-column:1 / -1"><span class="k">PVF SHA256</span><span class="v mono" style="font-size:11.5px">${esc(a.pvfSha256 || '--')}</span></div>
        </div>`;
    } else {
      $('activePvfBox').className = 'empty-box';
      $('activePvfBox').textContent = '尚未发布正式 PVF 版本草稿（当前客户端默认走内置 6 路清单同步 Script.pvf）';
    }
  }

  $('btnPackPvf').onclick = async () => {
    const btn = $('btnPackPvf');
    btn.disabled = true; btn.textContent = '正在打包并计算 SHA256…';
    try {
      const res = await api('/api/admin/console/pvf-release/pack', {
        method: 'POST',
        body: {
          sourcePvfPath: $('inpPvfSrc').value.trim(),
          outputPvfPath: $('inpPvfOut').value.trim(),
          secretKey: $('inpPvfKey').value
        }
      });
      toast(res.message);
      await loadPvfRelease();
    } catch (err) { toast(err.message, true); }
    finally { btn.disabled = false; btn.textContent = '打包并生成更新 ZIP'; }
  };
  $('btnDownloadPvfZip').onclick = () => downloadUrl('/api/admin/console/pvf-release/download-zip');
  $('btnSavePvfDraft').onclick = async () => {
    try {
      const res = await api('/api/admin/console/pvf-release/draft', {
        method: 'POST',
        body: {
          version: $('inpPvfVer').value.trim(),
          updateDirectUrl: $('inpPvfUrl').value.trim(),
          fullClientUrl: $('inpFullClientUrl').value.trim(),
          enabled: $('chkPvfEnabled').checked
        }
      });
      toast(res.message || '草稿已保存');
    } catch (err) { toast(err.message, true); }
  };
  $('btnPublishPvf').onclick = async () => {
    try {
      const res = await api('/api/admin/console/pvf-release/publish', {
        method: 'POST',
        body: {
          version: $('inpPvfVer').value.trim(),
          updateDirectUrl: $('inpPvfUrl').value.trim(),
          fullClientUrl: $('inpFullClientUrl').value.trim(),
          enabled: $('chkPvfEnabled').checked
        }
      });
      toast(res.message);
      await loadPvfRelease();
    } catch (err) { toast(err.message, true); }
  };
  $('btnLoadActivePvf').onclick = () => {
    if (!state.pvfActive) return toast('当前暂无已发布版本', true);
    fillPvfDraftUi(state.pvfActive, true);
    toast('已载入当前发布版本至草稿');
  };
  $('btnRefreshPvfRel').onclick = loadPvfRelease;

  /* ================= PAGE 5: LAUNCHER RELEASE ================= */
  async function loadLauncherRelease() {
    const res = await api('/api/admin/console/launcher-release');
    const st = res.state || {};
    const chk = res.check || {};
    $('inpLauncherName').value = st.launcherName || '95轮回登录器';
    $('inpLauncherUrl').value = st.directZipUrl || '';
    $('lncBaseBadge').className = 'badge ' + (st.baseExeAvailable ? 'ok' : 'warn');
    $('lncBaseBadge').textContent = st.baseExeAvailable ? '内置 v50 模板就绪' : '未放置基础模板';

    if (st.lastGeneratedZipName) {
      $('lncGenBox').style.display = '';
      $('lncGenBox').innerHTML = `
        <div class="kv-row">
          <div><div style="font-size:12px;color:var(--text-3)">最新生成的配套登录器包</div><div class="mono" style="font-size:12.5px;color:var(--gold-100)">${esc(st.lastGeneratedZipName)} (${fmtBytes(st.lastGeneratedBytes)})</div></div>
          <button class="btn btn-gold btn-sm" id="btnDlGenLauncher">下载 ZIP</button>
        </div>`;
      $('btnDlGenLauncher').onclick = () => downloadUrl('/api/admin/console/launcher-release/download/' + encodeURIComponent(st.lastGeneratedZipName));
    } else {
      $('lncGenBox').style.display = 'none';
    }

    const bMap = { idle: ['空闲', 'muted'], checking: ['下载校验中…', 'warn'], passed: ['校验通过', 'ok'], failed: ['校验失败', 'err'] };
    const [bl, bc] = bMap[chk.status] || ['空闲', 'muted'];
    $('lncCheckBadge').className = 'badge ' + bc;
    $('lncCheckBadge').textContent = bl;
    if (chk.status === 'checking') {
      $('lncCheckBody').innerHTML = `<div>正在下载并验证，已下载 <strong class="mono" style="color:var(--gold-100)">${fmtBytes(chk.downloadedBytes)}</strong>${chk.totalBytes > 0 ? ' / ' + fmtBytes(chk.totalBytes) : ''}</div><div class="mono" style="color:var(--text-3);margin-top:4px">开始时间：${esc(fmtTime(chk.startedAt))}</div>`;
      scheduleLauncherPoll();
    } else if (chk.status === 'passed') {
      $('lncCheckBody').innerHTML = `<div style="color:var(--emerald)">验证通过并已自动发布（${fmtBytes(chk.downloadedBytes)}）</div><div class="mono" style="font-size:11.5px;color:var(--text-3);margin-top:4px">SHA256: ${esc(chk.sha256)}</div><div class="mono" style="font-size:11.5px;color:var(--text-3)">完成时间：${esc(fmtTime(chk.finishedAt))}</div>`;
    } else if (chk.status === 'failed') {
      $('lncCheckBody').innerHTML = `<div style="color:var(--rose)">直链校验失败：${esc(chk.error)}</div><div class="mono" style="font-size:11.5px;color:var(--text-3);margin-top:4px">时间：${esc(fmtTime(chk.finishedAt))}</div>`;
    } else {
      $('lncCheckBody').textContent = '暂无正在执行的直链验证任务。';
    }

    if (st.activeVerifiedUrl) {
      $('lncActiveBody').className = '';
      $('lncActiveBody').innerHTML = `
        <div style="display:flex;flex-direction:column;gap:8px">
          <div class="kv-row"><span class="k">已验证直链</span><span class="v mono" style="font-size:11.5px">${esc(st.activeVerifiedUrl)}</span></div>
          <div class="kv-row"><span class="k">大小 / 发布时间</span><span class="v mono">${fmtBytes(st.activeBytes)} · ${esc(fmtTime(st.activePublishedAt))}</span></div>
          <div class="kv-row"><span class="k">SHA256</span><span class="v mono" style="font-size:11.5px">${esc(st.activeSha256)}</span></div>
        </div>`;
    } else {
      $('lncActiveBody').className = 'empty-box';
      $('lncActiveBody').textContent = '尚未通过直链校验发布外部登录器包';
    }
  }

  function scheduleLauncherPoll() {
    clearTimeout(state.launcherPoll);
    state.launcherPoll = setTimeout(() => { if (state.page === 'launcher') loadLauncherRelease(); }, 1500);
  }

  $('btnSaveLauncher').onclick = async () => {
    try {
      const res = await api('/api/admin/console/launcher-release/settings', {
        method: 'POST',
        body: { launcherName: $('inpLauncherName').value.trim(), directZipUrl: $('inpLauncherUrl').value.trim() }
      });
      toast(res.message);
      await loadLauncherRelease();
    } catch (err) { toast(err.message, true); }
  };
  $('btnGenLauncher').onclick = async () => {
    const btn = $('btnGenLauncher');
    btn.disabled = true; btn.textContent = '正在打包…';
    try {
      const res = await api('/api/admin/console/launcher-release/generate', {
        method: 'POST',
        body: { launcherName: $('inpLauncherName').value.trim(), directZipUrl: $('inpLauncherUrl').value.trim() }
      });
      toast(res.message);
      await loadLauncherRelease();
    } catch (err) { toast(err.message, true); }
    finally { btn.disabled = false; btn.textContent = '生成配套登录器包'; }
  };
  $('btnVerifyLauncher').onclick = async () => {
    try {
      const res = await api('/api/admin/console/launcher-release/verify', {
        method: 'POST',
        body: { directZipUrl: $('inpLauncherUrl').value.trim() }
      });
      toast(res.message);
      await loadLauncherRelease();
    } catch (err) { toast(err.message, true); }
  };

  /* ================= PAGE 6: BACKUPS & RESTORE ================= */
  async function loadBackups() {
    const res = await api('/api/admin/console/backups');
    const d = res.data || {};
    const draft = d.draft || {};
    const eff = d.effective || {};

    $('bakDraftRev').textContent = `草稿修订 ${draft.draftRevision || 1}`;
    $('chkAutoBak').checked = !!draft.enabled;
    $('inpBakHours').value = draft.intervalHours || 1;
    $('inpBakKeep').value = draft.keepCount || 20;

    $('bakEffectiveStr').textContent = `${eff.enabled ? '开启' : '关闭'} / 每 ${eff.intervalHours} 小时 / 保留 ${eff.keepCount} 份`;
    $('bakNextStr').textContent = eff.nextRunUtc ? fmtTime(eff.nextRunUtc) : '未启用';
    $('bakDirStr').textContent = eff.backupDir || '--';

    const vers = d.versions || [];
    if (!vers.length) {
      $('bakPolicyVersions').innerHTML = '<div class="empty-box">尚未发布备份策略版本</div>';
    } else {
      $('bakPolicyVersions').innerHTML = `
        <div class="table-wrap"><table class="tbl">
          <thead><tr><th>版本</th><th>策略内容</th><th>发布时间</th><th style="text-align:right">操作</th></tr></thead>
          <tbody>${vers.slice(0, 6).map(v => `
            <tr>
              <td class="mono" style="color:var(--gold-100)">v${v.version}</td>
              <td>${v.enabled ? `开启 · 每 ${v.intervalHours}h · 留 ${v.keepCount} 份` : '已关闭'}</td>
              <td class="mono">${esc(fmtTime(v.publishedAt))}</td>
              <td style="text-align:right"><button class="btn btn-sm" data-rb="${v.version}">回滚策略</button></td>
            </tr>
          `).join('')}</tbody>
        </table></div>`;
      $('bakPolicyVersions').querySelectorAll('[data-rb]').forEach(btn => {
        btn.onclick = async () => {
          try {
            const r = await api('/api/admin/console/backups/policy/rollback', { method: 'POST', body: { version: Number(btn.dataset.rb) } });
            toast(r.message);
            await loadBackups();
          } catch (err) { toast(err.message, true); }
        };
      });
    }

    const rs = d.restoreState || { status: 'idle', step: '暂无恢复任务' };
    const rsColor = rs.status === 'succeeded' ? 'var(--emerald)' : (rs.status === 'failed' ? 'var(--rose)' : (rs.status === 'running' ? 'var(--amber)' : 'var(--text-2)'));
    $('restoreStatusBox').innerHTML = `<div style="color:${rsColor};font-weight:600">${esc(rs.step || '暂无恢复任务')}</div>` +
      (rs.error ? `<div style="color:var(--rose);margin-top:4px;font-size:12px">${esc(rs.error)}</div>` : '');
    if (rs.status === 'running') {
      clearTimeout(state.restorePoll);
      state.restorePoll = setTimeout(() => { if (state.page === 'backups') loadBackups(); }, 1500);
    }

    const baks = d.backups || [];
    if (!baks.length) {
      $('bakRows').innerHTML = '<tr><td colspan="4" style="color:var(--text-3);text-align:center">暂无备份文件，点击右上角「立即备份」生成首个热备包</td></tr>';
    } else {
      $('bakRows').innerHTML = baks.map(b => `
        <tr>
          <td class="mono">${esc(b.name)}</td>
          <td class="mono">${fmtBytes(b.bytes)}</td>
          <td class="mono">${esc(fmtTime(b.createdAt))}</td>
          <td style="text-align:right">
            <button class="btn btn-sm" data-dlbak="${esc(b.name)}">下载</button>
            <button class="btn btn-danger btn-sm" data-rstbak="${esc(b.name)}" style="margin-left:6px">覆盖还原</button>
          </td>
        </tr>
      `).join('');
      $('bakRows').querySelectorAll('[data-dlbak]').forEach(b => {
        b.onclick = () => downloadUrl('/api/admin/console/backups/download/' + encodeURIComponent(b.dataset.dlbak));
      });
      $('bakRows').querySelectorAll('[data-rstbak]').forEach(b => {
        b.onclick = () => confirmRestore(b.dataset.rstbak);
      });
    }
  }

  function confirmRestore(fileName) {
    openModal('确认数据库覆盖还原', `
      <div class="banner warn">
        即将使用 <strong class="mono">${esc(fileName)}</strong> 覆盖当前游戏数据库 <code>game.db</code>！<br/>
        系统会先自动创建 <code>pre_restore</code> 安全快照，再安全停服、覆盖还原并重启服务端。
      </div>
      <div class="field">
        <label>输入 <code>RESTORE</code> 确认执行覆盖还原</label>
        <input class="input mono" id="mRestConf" placeholder="RESTORE" />
      </div>
    `, `
      <button class="btn" id="mCRest">取消</button>
      <button class="btn btn-danger" id="mDoRest">确认覆盖还原</button>
    `);
    $('mCRest').onclick = closeModal;
    $('mDoRest').onclick = async () => {
      if ($('mRestConf').value.trim().toUpperCase() !== 'RESTORE')
        return toast('请输入 RESTORE 确认还原', true);
      closeModal();
      try {
        const res = await api('/api/admin/console/backups/restore', { method: 'POST', body: { fileName } });
        toast(res.message);
        await loadBackups();
      } catch (err) { toast(err.message, true); }
    };
  }

  $('btnBakSavePreview').onclick = async () => {
    const payload = {
      enabled: $('chkAutoBak').checked,
      intervalHours: Math.max(1, Number($('inpBakHours').value || 1)),
      keepCount: Math.max(1, Number($('inpBakKeep').value || 20))
    };
    try {
      await api('/api/admin/console/backups/draft', { method: 'POST', body: payload });
      openModal('预览并发布自动备份策略', `
        <div class="kv-row" style="margin-bottom:8px"><span class="k">自动备份开关</span><span class="v">${payload.enabled ? '开启' : '关闭'}</span></div>
        <div class="kv-row" style="margin-bottom:8px"><span class="k">备份间隔</span><span class="v mono">每 ${payload.intervalHours} 小时</span></div>
        <div class="kv-row"><span class="k">保留份数</span><span class="v mono">${payload.keepCount} 份</span></div>
      `, `
        <button class="btn" id="mCBakPub">仅保留草稿</button>
        <button class="btn btn-gold" id="mDoBakPub">确认发布生效</button>
      `);
      $('mCBakPub').onclick = () => { closeModal(); loadBackups(); };
      $('mDoBakPub').onclick = async () => {
        try {
          const r = await api('/api/admin/console/backups/policy/publish', { method: 'POST', body: payload });
          closeModal();
          toast(r.message);
          await loadBackups();
        } catch (err) { toast(err.message, true); }
      };
    } catch (err) { toast(err.message, true); }
  };
  $('btnBakReloadDraft').onclick = async () => { await loadBackups(); toast('已重新读取共享草稿'); };
  $('btnBakRebuildDraft').onclick = async () => {
    try {
      const r = await api('/api/admin/console/backups/draft/rebuild', { method: 'POST' });
      toast(r.message);
      await loadBackups();
    } catch (err) { toast(err.message, true); }
  };
  $('btnRefreshRestore').onclick = loadBackups;
  $('btnRefreshBaks').onclick = loadBackups;
  $('btnRunBackupNow').onclick = async () => {
    const btn = $('btnRunBackupNow');
    btn.disabled = true; btn.textContent = '备份中…';
    try {
      const res = await api('/api/admin/backups/run', { method: 'POST', body: {} });
      toast(res.message || '立即备份成功');
      await loadBackups();
    } catch (err) { toast(err.message, true); }
    finally { btn.disabled = false; btn.textContent = '立即备份'; }
  };
  $('btnImportBak').onclick = () => $('inpImportBak').click();
  $('inpImportBak').onchange = async e => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;
    toast(`正在上传并校验备份包 ${file.name}…`);
    try {
      const res = await uploadFileWithProgress('/api/admin/console/backups/import', file, {});
      toast(res.message);
      await loadBackups();
    } catch (err) { toast(err.message, true); }
  };

  /* ================= PAGE 7: DIAGNOSTICS & LOGS ================= */
  async function loadDiagnostics() {
    const res = await api('/api/admin/console/diagnostics');
    const d = res.data || {};
    const zips = d.diagnostics || [];
    if (zips.length) {
      $('diagZipsCard').style.display = '';
      $('diagZipRows').innerHTML = zips.map(z => `
        <tr>
          <td class="mono" style="color:var(--gold-100)">${esc(z.name)}</td>
          <td class="mono">${fmtBytes(z.bytes)}</td>
          <td class="mono">${esc(fmtTime(z.createdAt))}</td>
          <td style="text-align:right"><button class="btn btn-gold btn-sm" data-dldiag="${esc(z.name)}">下载 ZIP</button></td>
        </tr>`).join('');
      $('diagZipRows').querySelectorAll('[data-dldiag]').forEach(b => {
        b.onclick = () => downloadUrl('/api/admin/console/diagnostics/download/' + encodeURIComponent(b.dataset.dldiag));
      });
    } else {
      $('diagZipsCard').style.display = 'none';
    }

    const shards = d.shards || [];
    if (!shards.length) {
      $('logShardRows').innerHTML = '<tr><td colspan="4" style="color:var(--text-3);text-align:center">暂无服务端日志分片</td></tr>';
    } else {
      $('logShardRows').innerHTML = shards.map(s => `
        <tr>
          <td class="mono">${esc(s.name)}</td>
          <td class="mono">${fmtBytes(s.bytes)}</td>
          <td class="mono">${esc(fmtTime(s.modifiedAt))}</td>
          <td style="text-align:right">
            <button class="btn btn-sm" data-viewshard="${esc(s.id)}">查看</button>
            <button class="btn btn-sm" data-dlshard="${esc(s.id)}" style="margin-left:6px">下载</button>
          </td>
        </tr>`).join('');
      $('logShardRows').querySelectorAll('[data-viewshard]').forEach(b => {
        b.onclick = () => openLogShard(b.dataset.viewshard);
      });
      $('logShardRows').querySelectorAll('[data-dlshard]').forEach(b => {
        b.onclick = () => downloadUrl('/api/admin/console/logs/shard/' + encodeURIComponent(b.dataset.dlshard) + '/download');
      });
    }
  }

  async function openLogShard(id) {
    try {
      const res = await api(`/api/admin/console/logs/shard/${encodeURIComponent(id)}?lines=500`);
      openModal(`日志分片查看 — ${res.name} (${fmtBytes(res.totalBytes)})`, `
        <div class="field" style="margin-bottom:10px">
          <input class="input" id="mLogFilter" placeholder="输入关键字实时筛选日志行…" />
        </div>
        <div class="log-viewer" id="mLogContent">${esc(res.content || '(空文件)')}</div>
      `, `
        <button class="btn" id="mLogDl">下载完整文件</button>
        <button class="btn btn-gold" id="mOk">关闭</button>
      `, true);
      const rawLines = (res.content || '').split('\n');
      $('mLogFilter').oninput = e => {
        const kw = e.target.value.trim().toLowerCase();
        const filtered = kw ? rawLines.filter(l => l.toLowerCase().includes(kw)) : rawLines;
        $('mLogContent').textContent = filtered.join('\n') || '(无匹配日志行)';
      };
      $('mLogDl').onclick = () => downloadUrl('/api/admin/console/logs/shard/' + encodeURIComponent(id) + '/download');
    } catch (err) { toast(err.message, true); }
  }

  async function packLogs(mode, minutes, startTime) {
    toast('正在收集日志并打包诊断 ZIP…');
    try {
      const res = await api('/api/admin/console/diagnostics/pack', {
        method: 'POST',
        body: { mode, minutes, startTime: startTime || '' }
      });
      toast(res.message);
      await loadDiagnostics();
      if (res.zipName) downloadUrl('/api/admin/console/diagnostics/download/' + encodeURIComponent(res.zipName));
    } catch (err) { toast(err.message, true); }
  }
  $('btnPack24h').onclick = () => packLogs('recent', 1440);
  $('btnPack1h').onclick = () => packLogs('recent', 60);
  $('btnPackMins').onclick = () => packLogs('recent', Math.max(1, Number($('inpPackMins').value || 30)));
  $('btnPackRange').onclick = () => {
    const st = $('inpPackStart').value;
    if (!st) return toast('请先选择起始时间', true);
    packLogs('range', Math.max(1, Number($('inpPackDur').value || 30)), new Date(st).toISOString());
  };
  $('btnRefreshLogs').onclick = loadDiagnostics;
  $('btnRefreshDiag1').onclick = loadDiagnostics;

  /* ================= PAGE 8: CONNECTION & SECURITY ================= */
  async function loadSecurity() {
    const d = await api('/api/admin/console/security');
    $('secServer').textContent = d.serverUrl || window.location.origin;
    $('secInstance').textContent = d.instanceId || 'local';
    $('secExpires').textContent = d.sessionExpiresAt ? fmtTime(d.sessionExpiresAt) : '当前有效';
    $('secRole').textContent = `${d.role} · ${d.roleDisplay}`;
    $('secSrvVer').textContent = d.release?.serverVersion || 'v50';
    $('secGmVer').textContent = d.release?.gmVersion || 'v50';
    $('secEngine').textContent = `${d.release?.engine || ''} (${d.release?.clientVersion || ''})`;
    $('secPairCode').textContent = d.pairing?.code || '----------------';
    $('chkPairingEnabled').checked = !!d.pairing?.enabled;
  }

  $('btnRefreshSec').onclick = loadSecurity;
  $('btnCopyPair').onclick = async () => {
    const code = $('secPairCode').textContent.trim();
    try { await navigator.clipboard.writeText(code); toast('已复制服务端配对码：' + code); }
    catch { toast('配对码：' + code); }
  };
  $('btnRotatePair').onclick = () => {
    openModal('重置配对码', '重置后旧配对码将立即失效，已登录会话不受影响。确认生成新的 16 位配对码？', `
      <button class="btn" id="mCRot">取消</button>
      <button class="btn btn-gold" id="mDoRot">确认重置</button>
    `);
    $('mCRot').onclick = closeModal;
    $('mDoRot').onclick = async () => {
      closeModal();
      try {
        const res = await api('/api/admin/console/security/rotate-pairing', { method: 'POST' });
        $('secPairCode').textContent = res.code;
        toast(res.message);
      } catch (err) { toast(err.message, true); }
    };
  };
  $('chkPairingEnabled').onchange = async e => {
    try {
      const res = await api('/api/admin/console/security/toggle-pairing', { method: 'POST', body: { enabled: e.target.checked } });
      toast(res.message);
    } catch (err) { toast(err.message, true); e.target.checked = !e.target.checked; }
  };
  $('btnChangePwd').onclick = async () => {
    const oldPassword = $('inpOldPwd').value, newPassword = $('inpNewPwd').value;
    if (!oldPassword || newPassword.length < 6) return toast('请填写旧密码与至少 6 位新密码', true);
    try {
      await api('/api/admin/password', { method: 'POST', body: { oldPassword, newPassword } });
      $('inpOldPwd').value = ''; $('inpNewPwd').value = '';
      toast('管理员密码已更新！');
    } catch (err) { toast(err.message, true); }
  };

  /* ================= BOOT & 5s AUTO POLL ================= */
  async function boot() {
    try {
      await api('/api/admin/me');
      hideLogin();
      await loadOverview();
    } catch {
      showLogin();
    }
    state.pollTimer = setInterval(() => {
      if (state.authed && state.page === 'overview') loadOverview().catch(() => {});
    }, 5000);
  }
  boot();
})();
