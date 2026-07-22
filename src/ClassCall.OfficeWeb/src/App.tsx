import {
  Badge,
  Button,
  Card,
  CardHeader,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Option,
  Radio,
  RadioGroup,
  Spinner,
  Switch,
  Tab,
  TabList,
  Text,
  Textarea,
  Tooltip,
} from "@fluentui/react-components";
import {
  Add24Regular,
  Alert24Regular,
  ArrowClockwise24Regular,
  CheckmarkCircle24Regular,
  Copy24Regular,
  Delete24Regular,
  Dismiss24Regular,
  Edit24Regular,
  History24Regular,
  Home24Regular,
  Info24Regular,
  People24Regular,
  Person24Regular,
  Search24Regular,
  Send24Regular,
  Settings24Regular,
  Warning24Regular,
} from "@fluentui/react-icons";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import {
  ApiError,
  apiRequest,
  getBootstrap,
  getHistory,
  mutateAdmin,
  normalizeAnnouncementResponse,
} from "./api";
import type {
  AnnouncementResponse,
  AnnouncementTemplate,
  BootstrapData,
  Device,
  HistoryRecord,
  IdentitySession,
  Sender,
  Severity,
} from "./types";
import { severityMeta } from "./types";

const CUSTOM_TEMPLATE_ID = "__custom__";
const IDENTITY_KEY = "classcall.identity.v1";
const SESSION_ID_KEY = "classcall.session-id.v1";
const REDUCED_MOTION_KEY = "classcall.reduced-motion.v1";
const IDENTITY_TIMEOUT_MS = 30 * 60 * 1000;

type ViewName = "send" | "history" | "admin";
type DeviceFilter = "all" | "online" | "offline";
type Notice = { intent: "success" | "error" | "warning" | "info"; title: string; body?: string };

const emptyBootstrap: BootstrapData = {
  isLocalAdmin: false,
  devices: [],
  senders: [],
  templates: [],
};

function createSessionId(): string {
  const existing = sessionStorage.getItem(SESSION_ID_KEY);
  if (existing) return existing;
  const next = globalThis.crypto?.randomUUID?.() ?? `${Date.now()}-${Math.random().toString(16).slice(2)}`;
  sessionStorage.setItem(SESSION_ID_KEY, next);
  return next;
}

function readIdentitySession(): IdentitySession {
  try {
    const raw = sessionStorage.getItem(IDENTITY_KEY);
    if (!raw) throw new Error("empty");
    const parsed = JSON.parse(raw) as Partial<IdentitySession>;
    const lastActivity = Number(parsed.lastActivity ?? 0);
    if (!parsed.ready || !Number.isFinite(lastActivity) || Date.now() - lastActivity >= IDENTITY_TIMEOUT_MS) {
      throw new Error("expired");
    }
    return {
      ready: true,
      senderId: typeof parsed.senderId === "string" ? parsed.senderId : null,
      anonymous: Boolean(parsed.anonymous),
      lastActivity,
    };
  } catch {
    return { ready: false, senderId: null, anonymous: false, lastActivity: 0 };
  }
}

function formatTime(value?: string): string {
  if (!value) return "—";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat("zh-CN", {
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
  }).format(date);
}

function statusLabel(status?: string): string {
  if (!status) return "等待状态";
  const labels: Record<string, string> = {
    queued: "已排队",
    accepted: "教室已接收",
    received: "教室已接收",
    maskshown: "遮罩已显示",
    mask_shown: "遮罩已显示",
    overlayshown: "正文已显示",
    overlay_shown: "正文已显示",
    bodyshown: "正文已显示",
    body_shown: "正文已显示",
    completed: "已完成",
    delivered: "已完成",
    expired: "已过期",
    failed: "失败",
    interrupted: "已中断",
    rejected: "设备拒绝",
    unauthorized: "配对已失效",
    offline: "设备离线",
    cancelled: "已取消",
    duplicate: "重复事件已忽略",
    pending: "等待投递",
    displaying: "正在显示",
    partialfailure: "部分失败",
    unknown: "状态未知",
  };
  return labels[status.toLowerCase()] ?? status;
}

function statusTone(status?: string): "success" | "danger" | "warning" | "informative" | "subtle" {
  const normalized = status?.toLowerCase() ?? "";
  if (["completed", "delivered", "bodyshown", "body_shown", "overlayshown", "overlay_shown"].includes(normalized)) return "success";
  if (["failed", "offline", "expired", "cancelled", "partialfailure", "interrupted", "rejected", "unauthorized"].includes(normalized)) return "danger";
  if (["queued", "accepted", "received", "maskshown", "mask_shown", "pending", "displaying", "duplicate"].includes(normalized)) return "informative";
  return "subtle";
}

function StatusBadge({ status }: { status?: string }) {
  return (
    <Badge appearance="tint" color={statusTone(status)} size="small">
      {statusLabel(status)}
    </Badge>
  );
}

function SeverityBadge({ severity }: { severity: Severity }) {
  const meta = severityMeta[severity];
  return (
    <span className={`severity-badge severity-${severity}`}>
      <span className="severity-dot" aria-hidden="true" />
      {meta.label}
    </span>
  );
}

function EmptyState({ icon, title, body, action }: { icon: ReactNode; title: string; body: string; action?: ReactNode }) {
  return (
    <div className="empty-state">
      <div className="empty-icon" aria-hidden="true">{icon}</div>
      <Text size={500} weight="semibold">{title}</Text>
      <Text className="muted-text">{body}</Text>
      {action}
    </div>
  );
}

function IdentityDialog({
  open,
  senders,
  onChoose,
}: {
  open: boolean;
  senders: Sender[];
  onChoose: (senderId: string | null, anonymous: boolean) => void;
}) {
  return (
    <Dialog open={open} modalType="alert">
      <DialogSurface className="identity-dialog">
        <DialogBody>
          <DialogTitle>这次由谁发起叫号？</DialogTitle>
          <DialogContent>
            <Text className="identity-description">
              不需要登录。选择后只用于本次消息署名，30 分钟无操作会自动退出身份。
            </Text>
            <div className="identity-grid">
              {senders.map((sender) => (
                <button className="identity-choice" key={sender.id} onClick={() => onChoose(sender.id, false)}>
                  <span className="identity-avatar"><Person24Regular /></span>
                  <span>{sender.name}</span>
                </button>
              ))}
              <button className="identity-choice objective" onClick={() => onChoose(null, true)}>
                <span className="identity-avatar"><Info24Regular /></span>
                <span>无身份客观叫号</span>
              </button>
            </div>
            {senders.length === 0 && (
              <MessageBar intent="info">
                <MessageBarBody>暂未配置教师身份，可先使用“无身份客观叫号”。</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function DeviceCard({ device, selected, onToggle }: { device: Device; selected: boolean; onToggle: () => void }) {
  const address = device.ip || device.host;
  const unavailable = !device.paired;
  return (
    <button
      type="button"
      className={`device-card ${selected ? "selected" : ""} ${!device.online ? "offline" : ""} ${unavailable ? "unpaired" : ""}`}
      onClick={onToggle}
      aria-pressed={selected}
      aria-disabled={unavailable}
      disabled={unavailable}
      title={unavailable ? `${device.name} 尚未配对，不能作为叫号目标` : undefined}
    >
      <span className={`presence-dot ${device.online ? "online" : "offline"}`} aria-hidden="true" />
      <span className="device-card-copy">
        <span className="device-card-title-row">
          <span className="device-card-title">{device.name}</span>
          {unavailable && <span className="device-unpaired-badge">未配对</span>}
        </span>
        <span className="device-card-meta">
          {unavailable ? "不可叫号" : device.online ? "在线" : "离线"}
          {address ? ` · ${address}${device.port ? `:${device.port}` : ""}` : ""}
        </span>
      </span>
      <span className={`selection-indicator ${selected ? "is-selected" : ""}`} aria-hidden="true">
        {selected && <CheckmarkCircle24Regular />}
      </span>
    </button>
  );
}

function HistoryPanel({ records, loading, error, onRefresh }: {
  records: HistoryRecord[];
  loading: boolean;
  error?: string;
  onRefresh: () => void;
}) {
  return (
    <section className="page-section">
      <div className="section-heading page-heading">
        <div>
          <Text as="h1" size={700} weight="semibold">投递记录</Text>
          <Text className="muted-text">状态来自教室端回执，不会将“已发出”冒充为“已显示”。</Text>
        </div>
        <Button icon={<ArrowClockwise24Regular />} appearance="subtle" onClick={onRefresh} disabled={loading}>
          刷新
        </Button>
      </div>
      {error && (
        <MessageBar intent="error"><MessageBarBody><MessageBarTitle>无法读取记录</MessageBarTitle>{error}</MessageBarBody></MessageBar>
      )}
      {loading && records.length === 0 ? (
        <div className="loading-panel"><Spinner label="正在加载投递记录…" /></div>
      ) : records.length === 0 ? (
        <EmptyState icon={<History24Regular />} title="还没有叫号记录" body="完成第一次叫号后，可在这里查看每个教室的真实投递状态。" />
      ) : (
        <div className="history-list">
          {records.map((record) => (
            <Card className="history-card" key={record.id}>
              <CardHeader
                header={
                  <div className="history-title-row">
                    <SeverityBadge severity={record.severity} />
                    <Text weight="semibold">{record.senderName || "无身份客观叫号"}</Text>
                    {record.status && <StatusBadge status={record.status} />}
                  </div>
                }
                description={<Text className="muted-text">{formatTime(record.createdAt)}</Text>}
              />
              <p className="history-body">{record.bodyText}</p>
              {record.deliveries.length > 0 && (
                <div className="delivery-list">
                  {record.deliveries.map((delivery, index) => (
                    <div className="delivery-row" key={`${delivery.deviceId ?? delivery.deviceName}-${index}`}>
                      <div>
                        <Text weight="semibold">{delivery.deviceName}</Text>
                        {delivery.detail && <Text size={200} className="delivery-detail">{delivery.detail}</Text>}
                      </div>
                      <div className="delivery-status">
                        <StatusBadge status={delivery.status} />
                        {delivery.updatedAt && <Text size={200} className="muted-text">{formatTime(delivery.updatedAt)}</Text>}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </Card>
          ))}
        </div>
      )}
    </section>
  );
}

interface AdminPanelProps {
  bootstrap: BootstrapData;
  onRefresh: () => Promise<void>;
  onNotice: (notice: Notice) => void;
}

function AdminPanel({ bootstrap, onRefresh, onNotice }: AdminPanelProps) {
  const [pairForm, setPairForm] = useState({ name: "", host: "", port: "", pin: "" });
  const [pairing, setPairing] = useState(false);
  const [senderName, setSenderName] = useState("");
  const [senderBusy, setSenderBusy] = useState(false);
  const [templateForm, setTemplateForm] = useState({ id: "", name: "", description: "", pattern: "", defaultSeverity: "normal" as Severity });
  const [templateBusy, setTemplateBusy] = useState(false);
  const [forceDelete, setForceDelete] = useState<{ device: Device; error: string } | null>(null);
  const [forceDeleting, setForceDeleting] = useState(false);

  const pairDevice = async (event: FormEvent) => {
    event.preventDefault();
    if (!/^\d{4}$/.test(pairForm.pin)) {
      onNotice({ intent: "warning", title: "请输入 4 位数字配对码" });
      return;
    }
    const port = Number(pairForm.port);
    if (!pairForm.host.trim() || !Number.isInteger(port) || port < 1 || port > 65535) {
      onNotice({ intent: "warning", title: "请检查设备地址和端口" });
      return;
    }
    setPairing(true);
    try {
      await mutateAdmin("/api/admin/devices/pair", "POST", {
        host: pairForm.host.trim(),
        port,
        pin: pairForm.pin,
        name: pairForm.name.trim() || undefined,
      });
      setPairForm({ name: "", host: "", port: "", pin: "" });
      await onRefresh();
      onNotice({ intent: "success", title: "教室设备已配对" });
    } catch (error) {
      onNotice({ intent: "error", title: "配对失败", body: error instanceof Error ? error.message : "未知错误" });
    } finally {
      setPairing(false);
    }
  };

  const deleteDevice = async (device: Device) => {
    if (!window.confirm(`确定删除“${device.name}”并尝试从教室端撤销配对吗？`)) return;
    try {
      await mutateAdmin(`/api/admin/devices/${encodeURIComponent(device.id)}`, "DELETE");
      await onRefresh();
      onNotice({ intent: "success", title: `已删除 ${device.name}`, body: "办公室端记录和教室端配对授权均已撤销。" });
    } catch (error) {
      const message = error instanceof Error ? error.message : "未知错误";
      if (error instanceof ApiError && (error.status === 409 || error.status === 502)) {
        setForceDelete({ device, error: message });
        onNotice({ intent: "error", title: "教室端撤销失败，尚未删除", body: "设备记录仍保留。请查看接下来的处理选项。" });
      } else {
        onNotice({ intent: "error", title: "删除设备失败", body: message });
      }
    }
  };

  const forceDeleteLocalRecord = async () => {
    if (!forceDelete || forceDeleting) return;
    const device = forceDelete.device;
    setForceDeleting(true);
    try {
      await mutateAdmin(`/api/admin/devices/${encodeURIComponent(device.id)}?force=true`, "DELETE");
      setForceDelete(null);
      await onRefresh();
      onNotice({
        intent: "warning",
        title: `已仅删除 ${device.name} 的本机记录`,
        body: "仅删除了办公室记录，教室端旧授权仍存在。之后必须到该教室 ClassIsland 插件的“已配对办公室”中手动撤销。",
      });
    } catch (error) {
      onNotice({ intent: "error", title: "仅删除本机记录也失败", body: error instanceof Error ? error.message : "未知错误" });
    } finally {
      setForceDeleting(false);
    }
  };

  const renameDevice = async (device: Device) => {
    const nextName = window.prompt("设备名称", device.name)?.trim();
    if (!nextName || nextName === device.name) return;
    try {
      await mutateAdmin(`/api/admin/devices/${encodeURIComponent(device.id)}`, "PUT", { name: nextName });
      await onRefresh();
      onNotice({ intent: "success", title: "设备名称已更新" });
    } catch (error) {
      onNotice({ intent: "error", title: "重命名失败", body: error instanceof Error ? error.message : "未知错误" });
    }
  };

  const addSender = async (event: FormEvent) => {
    event.preventDefault();
    const displayName = senderName.trim();
    if (!displayName) return;
    setSenderBusy(true);
    try {
      await mutateAdmin("/api/admin/senders", "POST", { displayName });
      setSenderName("");
      await onRefresh();
      onNotice({ intent: "success", title: "发送身份已添加" });
    } catch (error) {
      onNotice({ intent: "error", title: "添加失败", body: error instanceof Error ? error.message : "未知错误" });
    } finally {
      setSenderBusy(false);
    }
  };

  const editSender = async (sender: Sender) => {
    const displayName = window.prompt("发送身份名称", sender.name)?.trim();
    if (!displayName || displayName === sender.name) return;
    try {
      await mutateAdmin(`/api/admin/senders/${encodeURIComponent(sender.id)}`, "PUT", { displayName });
      await onRefresh();
      onNotice({ intent: "success", title: "身份名称已更新" });
    } catch (error) {
      onNotice({ intent: "error", title: "更新失败", body: error instanceof Error ? error.message : "未知错误" });
    }
  };

  const deleteSender = async (sender: Sender) => {
    if (!window.confirm(`确定删除发送身份“${sender.name}”吗？`)) return;
    try {
      await mutateAdmin(`/api/admin/senders/${encodeURIComponent(sender.id)}`, "DELETE");
      await onRefresh();
      onNotice({ intent: "success", title: "发送身份已删除" });
    } catch (error) {
      onNotice({ intent: "error", title: "删除失败", body: error instanceof Error ? error.message : "未知错误" });
    }
  };

  const saveTemplate = async (event: FormEvent) => {
    event.preventDefault();
    if (!templateForm.name.trim() || !templateForm.pattern.trim()) {
      onNotice({ intent: "warning", title: "请填写模板名称和正文" });
      return;
    }
    const variables = [...templateForm.pattern.matchAll(/\{([^{}]+)\}/g)]
      .map((match) => match[1].trim())
      .filter((key, index, keys) => key && keys.indexOf(key) === index);
    setTemplateBusy(true);
    try {
      const path = templateForm.id
        ? `/api/admin/templates/${encodeURIComponent(templateForm.id)}`
        : "/api/admin/templates";
      await mutateAdmin(path, templateForm.id ? "PUT" : "POST", {
        name: templateForm.name.trim(),
        description: templateForm.description.trim(),
        pattern: templateForm.pattern.trim(),
        defaultSeverity: templateForm.defaultSeverity,
        variables,
      });
      setTemplateForm({ id: "", name: "", description: "", pattern: "", defaultSeverity: "normal" });
      await onRefresh();
      onNotice({ intent: "success", title: templateForm.id ? "模板已更新" : "模板已添加" });
    } catch (error) {
      onNotice({ intent: "error", title: "保存模板失败", body: error instanceof Error ? error.message : "未知错误" });
    } finally {
      setTemplateBusy(false);
    }
  };

  const startEditTemplate = (template: AnnouncementTemplate) => {
    setTemplateForm({ id: template.id, name: template.name, description: template.description ?? "", pattern: template.content, defaultSeverity: template.defaultSeverity });
    document.getElementById("template-editor")?.scrollIntoView({ behavior: "smooth", block: "center" });
  };

  const deleteTemplate = async (template: AnnouncementTemplate) => {
    if (!window.confirm(`确定删除模板“${template.name}”吗？`)) return;
    try {
      await mutateAdmin(`/api/admin/templates/${encodeURIComponent(template.id)}`, "DELETE");
      await onRefresh();
      onNotice({ intent: "success", title: "模板已删除" });
    } catch (error) {
      onNotice({ intent: "error", title: "删除模板失败", body: error instanceof Error ? error.message : "未知错误" });
    }
  };

  return (
    <section className="page-section admin-page">
      <Dialog
        open={Boolean(forceDelete)}
        onOpenChange={(_, data) => {
          if (!data.open && !forceDeleting) setForceDelete(null);
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>无法从教室端撤销配对</DialogTitle>
            <DialogContent>
              <MessageBar intent="error">
                <MessageBarBody>
                  <MessageBarTitle>远端撤销失败</MessageBarTitle>
                  {forceDelete?.error}
                </MessageBarBody>
              </MessageBar>
              <div className="force-delete-warning">
                <p>“{forceDelete?.device.name}”的办公室端记录尚未删除，因此现在取消不会丢失设备信息。</p>
                <p><strong>仅删除办公室记录</strong>不会撤销教室端已有授权，教室端旧授权仍存在。之后必须前往该教室，在 ClassIsland 插件的“已配对办公室”列表中手动撤销本服务器。</p>
              </div>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" disabled={forceDeleting} onClick={() => setForceDelete(null)}>保留设备记录</Button>
              <Button className="danger-button" appearance="primary" disabled={forceDeleting} onClick={() => void forceDeleteLocalRecord()}>
                {forceDeleting ? "正在删除…" : "仍要仅删除办公室记录"}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <div className="section-heading page-heading">
        <div>
          <Text as="h1" size={700} weight="semibold">本机管理</Text>
          <Text className="muted-text">此入口仅在办公室服务器本机可见。</Text>
        </div>
        <Button icon={<ArrowClockwise24Regular />} appearance="subtle" onClick={() => void onRefresh()}>刷新</Button>
      </div>

      <div className="admin-grid">
        <Card className="admin-card server-card">
          <CardHeader header={<Text weight="semibold">服务器信息</Text>} description={<Text className="muted-text">老师手机和电脑访问以下地址</Text>} />
          <div className="server-addresses">
            {(bootstrap.serverInfo?.addresses.length ? bootstrap.serverInfo.addresses : [window.location.origin]).map((address) => (
              <div className="server-address" key={address}>
                <code>{address}</code>
                <Tooltip content="复制地址" relationship="label">
                  <Button
                    appearance="subtle"
                    size="small"
                    icon={<Copy24Regular />}
                    aria-label="复制地址"
                    onClick={() => void navigator.clipboard.writeText(address).then(
                      () => onNotice({ intent: "success", title: "地址已复制" }),
                      () => onNotice({ intent: "error", title: "复制失败，请手动选中地址" }),
                    )}
                  />
                </Tooltip>
              </div>
            ))}
          </div>
          <div className="server-meta">
            {bootstrap.serverInfo?.name && <span>{bootstrap.serverInfo.name}</span>}
            {bootstrap.serverInfo?.version && <span>版本 {bootstrap.serverInfo.version}</span>}
            {bootstrap.serverInfo?.port && <span>端口 {bootstrap.serverInfo.port}</span>}
          </div>
        </Card>

        <Card className="admin-card pair-card">
          <CardHeader header={<Text weight="semibold">配对新教室</Text>} description={<Text className="muted-text">使用教室 ClassIsland 插件中显示的 4 位配对码</Text>} />
          <form className="form-grid pair-form" onSubmit={pairDevice}>
            <Field label="设备名称（可选）"><Input value={pairForm.name} onChange={(_, data) => setPairForm((old) => ({ ...old, name: data.value }))} placeholder="例如：三年级 1 班" /></Field>
            <Field label="教室 IP / 主机名" required><Input value={pairForm.host} onChange={(_, data) => setPairForm((old) => ({ ...old, host: data.value }))} placeholder="192.168.1.31" required /></Field>
            <Field label="端口" required><Input type="number" min={1} max={65535} value={pairForm.port} onChange={(_, data) => setPairForm((old) => ({ ...old, port: data.value }))} placeholder="45871" required /></Field>
            <Field label="4 位配对码" required><Input inputMode="numeric" maxLength={4} value={pairForm.pin} onChange={(_, data) => setPairForm((old) => ({ ...old, pin: data.value.replace(/\D/g, "").slice(0, 4) }))} placeholder="0000" required /></Field>
            <Button type="submit" appearance="primary" icon={<Add24Regular />} disabled={pairing}>{pairing ? "正在配对…" : "配对并添加"}</Button>
          </form>
        </Card>
      </div>

      <Card className="admin-card wide-card">
        <CardHeader header={<Text weight="semibold">教室设备</Text>} description={<Text className="muted-text">设备数量不受限制，新增班级配对后会自动出现在叫号页。</Text>} />
        {bootstrap.devices.length === 0 ? (
          <EmptyState icon={<Home24Regular />} title="暂无已配对教室" body="请使用上方表单配对第一台教室设备。" />
        ) : (
          <div className="admin-list">
            {bootstrap.devices.map((device) => (
              <div className="admin-list-row" key={device.id}>
                <span className={`presence-dot ${device.online ? "online" : "offline"}`} />
                <div className="admin-list-main"><div className="admin-device-title"><Text weight="semibold">{device.name}</Text>{!device.paired && <Badge appearance="tint" color="warning">未配对</Badge>}</div><Text size={200} className="muted-text">{device.ip || device.host || "未知地址"}{device.port ? `:${device.port}` : ""} · {!device.paired ? "不可叫号，请重新配对" : device.online ? "在线" : `离线，最后在线 ${formatTime(device.lastSeen)}`}</Text></div>
                <div className="row-actions"><Button appearance="subtle" size="small" icon={<Edit24Regular />} onClick={() => void renameDevice(device)}>重命名</Button><Button appearance="subtle" size="small" icon={<Delete24Regular />} onClick={() => void deleteDevice(device)}>删除</Button></div>
              </div>
            ))}
          </div>
        )}
      </Card>

      <div className="admin-grid">
        <Card className="admin-card">
          <CardHeader header={<Text weight="semibold">发送身份</Text>} description={<Text className="muted-text">只用于叫号署名，不是登录账号</Text>} />
          <form className="inline-add-form" onSubmit={addSender}><Input value={senderName} onChange={(_, data) => setSenderName(data.value)} placeholder="例如：王老师" aria-label="新身份名称" /><Button type="submit" icon={<Add24Regular />} appearance="primary" disabled={senderBusy || !senderName.trim()}>添加</Button></form>
          <div className="admin-list compact">
            {bootstrap.senders.map((sender) => (
              <div className="admin-list-row" key={sender.id}><span className="round-icon"><Person24Regular /></span><Text className="admin-list-main" weight="semibold">{sender.name}</Text><div className="row-actions icon-actions"><Button appearance="subtle" size="small" icon={<Edit24Regular />} aria-label={`编辑${sender.name}`} onClick={() => void editSender(sender)} /><Button appearance="subtle" size="small" icon={<Delete24Regular />} aria-label={`删除${sender.name}`} onClick={() => void deleteSender(sender)} /></div></div>
            ))}
          </div>
        </Card>

        <Card className="admin-card" id="template-editor">
          <CardHeader header={<Text weight="semibold">{templateForm.id ? "编辑模板" : "新建模板"}</Text>} description={<Text className="muted-text">用花括号定义动态字段，如 {"{学生}"}</Text>} />
          <form className="form-grid" onSubmit={saveTemplate}>
            <Field label="模板名称" required><Input value={templateForm.name} onChange={(_, data) => setTemplateForm((old) => ({ ...old, name: data.value }))} placeholder="去办公室" /></Field>
            <Field label="说明"><Input value={templateForm.description} onChange={(_, data) => setTemplateForm((old) => ({ ...old, description: data.value }))} placeholder="可选" /></Field>
            <Field label="模板正文" required><Textarea resize="vertical" rows={4} value={templateForm.pattern} onChange={(_, data) => setTemplateForm((old) => ({ ...old, pattern: data.value }))} placeholder="{X老师}请{学生}前往{地点}，{事项}" /></Field>
            <Field label="默认权重"><Dropdown selectedOptions={[templateForm.defaultSeverity]} value={severityMeta[templateForm.defaultSeverity].label} onOptionSelect={(_, data) => setTemplateForm((old) => ({ ...old, defaultSeverity: (data.optionValue as Severity) || "normal" }))}>{(Object.keys(severityMeta) as Severity[]).map((item) => <Option key={item} value={item}>{severityMeta[item].label}</Option>)}</Dropdown></Field>
            <div className="form-actions"><Button type="submit" appearance="primary" disabled={templateBusy}>{templateBusy ? "正在保存…" : templateForm.id ? "保存修改" : "添加模板"}</Button>{templateForm.id && <Button type="button" appearance="subtle" onClick={() => setTemplateForm({ id: "", name: "", description: "", pattern: "", defaultSeverity: "normal" })}>取消编辑</Button>}</div>
          </form>
        </Card>
      </div>

      <Card className="admin-card wide-card">
        <CardHeader header={<Text weight="semibold">叫号模板</Text>} description={<Text className="muted-text">手机和电脑上会自动同步这些模板</Text>} />
        {bootstrap.templates.length === 0 ? <EmptyState icon={<Info24Regular />} title="暂无预置模板" body="可在上方新建，用花括号定义需要填写的字段。" /> : (
          <div className="template-admin-grid">{bootstrap.templates.map((template) => <div className="template-admin-item" key={template.id}><div><Text weight="semibold">{template.name}</Text><p>{template.content}</p><div className="variable-chips">{template.variables.map((variable) => <Badge key={variable.key} appearance="outline">{variable.label}</Badge>)}</div></div><div className="row-actions"><Button appearance="subtle" size="small" icon={<Edit24Regular />} onClick={() => startEditTemplate(template)}>编辑</Button><Button appearance="subtle" size="small" icon={<Delete24Regular />} onClick={() => void deleteTemplate(template)}>删除</Button></div></div>)}</div>
        )}
      </Card>
    </section>
  );
}

export default function App() {
  const [bootstrap, setBootstrap] = useState<BootstrapData>(emptyBootstrap);
  const [loading, setLoading] = useState(true);
  const [bootstrapError, setBootstrapError] = useState("");
  const [activeView, setActiveView] = useState<ViewName>("send");
  const [identity, setIdentity] = useState<IdentitySession>(() => readIdentitySession());
  const identityRef = useRef(identity);
  const [reducedMotion, setReducedMotion] = useState(() => localStorage.getItem(REDUCED_MOTION_KEY) === "true");
  const [notice, setNotice] = useState<Notice | null>(null);
  const [selectedDevices, setSelectedDevices] = useState<Set<string>>(new Set());
  const [deviceSearch, setDeviceSearch] = useState("");
  const [deviceFilter, setDeviceFilter] = useState<DeviceFilter>("all");
  const [selectedTemplateId, setSelectedTemplateId] = useState(CUSTOM_TEMPLATE_ID);
  const [variables, setVariables] = useState<Record<string, string>>({});
  const [customText, setCustomText] = useState("");
  const [severity, setSeverity] = useState<Severity>("normal");
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const [immediateConfirmOpen, setImmediateConfirmOpen] = useState(false);
  const [sendResult, setSendResult] = useState<AnnouncementResponse | null>(null);
  const [history, setHistory] = useState<HistoryRecord[]>([]);
  const [historyLoading, setHistoryLoading] = useState(false);
  const [historyError, setHistoryError] = useState("");

  useEffect(() => { identityRef.current = identity; }, [identity]);

  const loadBootstrap = useCallback(async (silent = false) => {
    if (!silent) setLoading(true);
    try {
      const data = await getBootstrap();
      setBootstrap(data);
      setBootstrapError("");
      setSelectedDevices((current) => new Set([...current].filter((id) => data.devices.some((device) => device.id === id && device.paired))));
      const currentIdentity = identityRef.current;
      if (currentIdentity.ready && !currentIdentity.anonymous && !data.senders.some((sender) => sender.id === currentIdentity.senderId)) {
        const expired = { ready: false, senderId: null, anonymous: false, lastActivity: 0 };
        setIdentity(expired);
        sessionStorage.removeItem(IDENTITY_KEY);
      }
      return data;
    } catch (error) {
      setBootstrapError(error instanceof Error ? error.message : "未知错误");
      throw error;
    } finally {
      if (!silent) setLoading(false);
    }
  }, []);

  const loadHistory = useCallback(async (silent = false) => {
    if (!silent) setHistoryLoading(true);
    try {
      const records = await getHistory();
      setHistory(records);
      setHistoryError("");
    } catch (error) {
      setHistoryError(error instanceof Error ? error.message : "未知错误");
    } finally {
      if (!silent) setHistoryLoading(false);
    }
  }, []);

  useEffect(() => { void loadBootstrap().catch(() => undefined); }, [loadBootstrap]);
  useEffect(() => {
    const timer = window.setInterval(() => {
      if (document.visibilityState === "visible") void loadBootstrap(true).catch(() => undefined);
    }, 15_000);
    return () => window.clearInterval(timer);
  }, [loadBootstrap]);

  useEffect(() => {
    if (activeView !== "history") return;
    void loadHistory();
    const timer = window.setInterval(() => {
      if (document.visibilityState === "visible") void loadHistory(true);
    }, 6_000);
    return () => window.clearInterval(timer);
  }, [activeView, loadHistory]);

  useEffect(() => {
    if (!identity.ready) return;
    let lastWrite = identity.lastActivity;
    const recordActivity = () => {
      const now = Date.now();
      if (now - lastWrite < 10_000) return;
      lastWrite = now;
      const next = { ...identityRef.current, lastActivity: now };
      identityRef.current = next;
      setIdentity(next);
      sessionStorage.setItem(IDENTITY_KEY, JSON.stringify(next));
    };
    const checkExpiry = () => {
      if (Date.now() - identityRef.current.lastActivity < IDENTITY_TIMEOUT_MS) return;
      const expired = { ready: false, senderId: null, anonymous: false, lastActivity: 0 };
      identityRef.current = expired;
      setIdentity(expired);
      sessionStorage.removeItem(IDENTITY_KEY);
      setNotice({ intent: "info", title: "已退出上次身份", body: "由于长时间无操作，请重新选择发送身份。" });
    };
    window.addEventListener("pointerdown", recordActivity);
    window.addEventListener("keydown", recordActivity);
    const timer = window.setInterval(checkExpiry, 30_000);
    return () => {
      window.removeEventListener("pointerdown", recordActivity);
      window.removeEventListener("keydown", recordActivity);
      window.clearInterval(timer);
    };
  }, [identity.ready]);

  useEffect(() => {
    document.documentElement.classList.toggle("reduce-motion", reducedMotion);
    localStorage.setItem(REDUCED_MOTION_KEY, String(reducedMotion));
  }, [reducedMotion]);

  useEffect(() => {
    if (!notice) return;
    const timer = window.setTimeout(() => setNotice(null), notice.intent === "error" ? 10_000 : 5_000);
    return () => window.clearTimeout(timer);
  }, [notice]);

  const selectedTemplate = useMemo(
    () => bootstrap.templates.find((template) => template.id === selectedTemplateId),
    [bootstrap.templates, selectedTemplateId],
  );

  const bodyText = useMemo(() => {
    if (!selectedTemplate) return customText.trim();
    return selectedTemplate.content.replace(/\{([^{}]+)\}/g, (full, rawKey: string) => {
      const key = rawKey.trim();
      return variables[key]?.trim() || full;
    }).trim();
  }, [customText, selectedTemplate, variables]);

  const missingVariables = useMemo(
    () => selectedTemplate?.variables.filter((variable) => variable.required && !variables[variable.key]?.trim()) ?? [],
    [selectedTemplate, variables],
  );

  const filteredDevices = useMemo(() => {
    const query = deviceSearch.trim().toLocaleLowerCase("zh-CN");
    return bootstrap.devices.filter((device) => {
      const matchesFilter = deviceFilter === "all" || (deviceFilter === "online" ? device.online : !device.online);
      const haystack = `${device.name} ${device.ip ?? ""} ${device.host ?? ""}`.toLocaleLowerCase("zh-CN");
      return matchesFilter && (!query || haystack.includes(query));
    });
  }, [bootstrap.devices, deviceFilter, deviceSearch]);

  const selectedDeviceList = bootstrap.devices.filter((device) => device.paired && selectedDevices.has(device.id));
  const selectedSenderName = identity.anonymous
    ? "无身份客观叫号"
    : bootstrap.senders.find((sender) => sender.id === identity.senderId)?.name ?? "未选择";
  const sendDisabledReason = selectedDeviceList.length === 0
    ? "请至少选择一个教室"
    : missingVariables.length > 0
      ? `请填写：${missingVariables.map((item) => item.label).join("、")}`
      : !bodyText
        ? "请填写叫号正文"
        : "";

  const chooseIdentity = (senderId: string | null, anonymous: boolean) => {
    const next = { ready: true, senderId, anonymous, lastActivity: Date.now() };
    identityRef.current = next;
    setIdentity(next);
    sessionStorage.setItem(IDENTITY_KEY, JSON.stringify(next));
    if (selectedTemplate?.variables.some((variable) => variable.key === "老师")) {
      const senderName = anonymous ? "" : bootstrap.senders.find((sender) => sender.id === senderId)?.name ?? "";
      setVariables((current) => ({ ...current, 老师: senderName.replace(/老师$/, "") }));
    }
  };

  const openIdentityPicker = () => {
    const cleared = { ready: false, senderId: null, anonymous: false, lastActivity: 0 };
    identityRef.current = cleared;
    setIdentity(cleared);
    sessionStorage.removeItem(IDENTITY_KEY);
  };

  const changeTemplate = (templateId: string) => {
    setSelectedTemplateId(templateId);
    setVariables({});
    const template = bootstrap.templates.find((item) => item.id === templateId);
    if (template) {
      const defaults: Record<string, string> = {};
      for (const variable of template.variables) {
        defaults[variable.key] = variable.key === "老师" && !identity.anonymous
          ? selectedSenderName.replace(/老师$/, "")
          : variable.defaultValue ?? "";
      }
      setVariables(defaults);
      setSeverity(template.defaultSeverity);
    }
  };

  const toggleDevice = (device: Device) => {
    if (!device.paired) return;
    setSelectedDevices((current) => {
      const next = new Set(current);
      if (next.has(device.id)) next.delete(device.id); else next.add(device.id);
      return next;
    });
  };

  const sendAnnouncement = async () => {
    if (sendDisabledReason || sendingRef.current) return;
    sendingRef.current = true;
    setSending(true);
    setSendResult(null);
    try {
      const raw = await apiRequest<unknown>("/api/announcements", {
        method: "POST",
        body: JSON.stringify({
          sessionId: createSessionId(),
          senderId: identity.anonymous ? null : identity.senderId,
          targetDeviceIds: selectedDeviceList.map((device) => device.id),
          severity,
          bodyText,
          templateId: selectedTemplate?.id ?? null,
          variables: selectedTemplate ? variables : {},
        }),
      });
      const result = normalizeAnnouncementResponse(raw);
      setSendResult(result);
      setNotice({
        intent: "success",
        title: "服务器已接受这次叫号",
        body: "正在等待教室端回执，可在投递记录中查看后续状态。",
      });
      void loadHistory(true);
    } catch (error) {
      setNotice({ intent: "error", title: "叫号未发送", body: error instanceof Error ? error.message : "未知错误" });
    } finally {
      sendingRef.current = false;
      setSending(false);
      setImmediateConfirmOpen(false);
    }
  };

  const requestSend = () => {
    if (sendDisabledReason || sending) return;
    if (severity === "immediate") setImmediateConfirmOpen(true);
    else void sendAnnouncement();
  };

  const selectVisible = () => {
    const onlineVisible = filteredDevices.filter((device) => device.online && device.paired).map((device) => device.id);
    setSelectedDevices((current) => new Set([...current, ...onlineVisible]));
  };

  if (loading && !bootstrapError) {
    return <main className="boot-screen"><div className="brand-mark"><Send24Regular /></div><Spinner size="large" label="正在连接 ClassCall 服务器…" /></main>;
  }

  if (bootstrapError && bootstrap.devices.length === 0 && bootstrap.templates.length === 0) {
    return (
      <main className="boot-screen error-screen">
        <div className="error-illustration"><Warning24Regular /></div>
        <Text as="h1" size={700} weight="semibold">无法连接叫号服务器</Text>
        <Text className="muted-text">{bootstrapError}</Text>
        <Button appearance="primary" icon={<ArrowClockwise24Regular />} onClick={() => void loadBootstrap().catch(() => undefined)}>重试</Button>
      </main>
    );
  }

  return (
    <div className="app-shell">
      <header className="top-bar">
        <div className="brand"><span className="brand-mark small"><Send24Regular /></span><div><Text weight="semibold">ClassCall</Text><Text size={200} className="brand-subtitle">叫号中心</Text></div></div>
        <div className="top-actions">
          <div className="server-health"><span className={`presence-dot ${bootstrapError ? "offline" : "online"}`} /><span>{bootstrapError ? "同步异常" : "服务正常"}</span></div>
          <Tooltip content={reducedMotion ? "已减少界面动画" : "减少界面动画"} relationship="label">
            <Switch checked={reducedMotion} onChange={(_, data) => setReducedMotion(data.checked)} label="减少动画" />
          </Tooltip>
        </div>
      </header>

      <aside className="side-nav">
        <nav aria-label="主导航">
          <button className={activeView === "send" ? "active" : ""} onClick={() => setActiveView("send")}><Send24Regular /><span>发起叫号</span></button>
          <button className={activeView === "history" ? "active" : ""} onClick={() => setActiveView("history")}><History24Regular /><span>投递记录</span></button>
          {bootstrap.isLocalAdmin && <button className={activeView === "admin" ? "active" : ""} onClick={() => setActiveView("admin")}><Settings24Regular /><span>本机管理</span></button>}
        </nav>
        <div className="identity-summary"><Text size={200} className="muted-text">当前发送身份</Text><div><span className="identity-avatar small"><Person24Regular /></span><Text weight="semibold">{selectedSenderName}</Text></div><Button appearance="subtle" size="small" onClick={openIdentityPicker}>切换身份</Button></div>
      </aside>

      <main className="main-content">
        {notice && (
          <div className="notice-wrap">
            <MessageBar intent={notice.intent}>
              <MessageBarBody><MessageBarTitle>{notice.title}</MessageBarTitle>{notice.body}</MessageBarBody>
              <Button appearance="transparent" size="small" icon={<Dismiss24Regular />} aria-label="关闭提示" onClick={() => setNotice(null)} />
            </MessageBar>
          </div>
        )}

        {activeView === "send" && (
          <section className="send-page page-section">
            <div className="section-heading page-heading"><div><Text as="h1" size={700} weight="semibold">发起叫号</Text><Text className="muted-text">选择教室、填写内容，确认无误后发送。</Text></div><Badge appearance="tint" color="informative">{selectedSenderName}</Badge></div>
            <div className="send-layout">
              <div className="composer-column">
                <Card className="work-card device-section-card">
                  <div className="step-heading"><span className="step-number">1</span><div><Text weight="semibold" size={500}>选择教室</Text><Text className="muted-text">{selectedDeviceList.length > 0 ? `已选 ${selectedDeviceList.length} 个教室` : "可多选；未配对设备不可选，仅在线设备能立即接收"}</Text></div></div>
                  <div className="device-toolbar"><Input className="device-search" contentBefore={<Search24Regular />} value={deviceSearch} onChange={(_, data) => setDeviceSearch(data.value)} placeholder="搜索班级或 IP" aria-label="搜索班级或 IP" /><TabList size="small" selectedValue={deviceFilter} onTabSelect={(_, data) => setDeviceFilter(data.value as DeviceFilter)}><Tab value="all">全部</Tab><Tab value="online">在线</Tab><Tab value="offline">离线</Tab></TabList><Button appearance="subtle" size="small" onClick={selectVisible}>全选当前在线</Button>{selectedDevices.size > 0 && <Button appearance="subtle" size="small" onClick={() => setSelectedDevices(new Set())}>清空</Button>}</div>
                  {filteredDevices.length === 0 ? <EmptyState icon={<Home24Regular />} title={bootstrap.devices.length === 0 ? "还没有教室设备" : "没有匹配的教室"} body={bootstrap.devices.length === 0 ? (bootstrap.isLocalAdmin ? "请到本机管理页配对教室 ClassIsland 插件。" : "请联系办公室主机管理员配对教室。") : "请更换搜索词或在线筛选条件。"} action={bootstrap.isLocalAdmin && bootstrap.devices.length === 0 ? <Button appearance="primary" onClick={() => setActiveView("admin")}>前往本机管理</Button> : undefined} /> : <div className="device-grid">{filteredDevices.map((device) => <DeviceCard key={device.id} device={device} selected={device.paired && selectedDevices.has(device.id)} onToggle={() => toggleDevice(device)} />)}</div>}
                </Card>

                <Card className="work-card content-card">
                  <div className="step-heading"><span className="step-number">2</span><div><Text weight="semibold" size={500}>填写叫号内容</Text><Text className="muted-text">预置模板会自动生成最终正文</Text></div></div>
                  <Field label="选择模板">
                    <Dropdown
                      className="template-picker"
                      listbox={{
                        className: "template-picker-listbox",
                      }}
                      value={selectedTemplate?.name ?? "自定义文本"}
                      selectedOptions={[selectedTemplateId]}
                      onOptionSelect={(_, data) => changeTemplate(String(data.optionValue ?? CUSTOM_TEMPLATE_ID))}
                    >
                      <Option value={CUSTOM_TEMPLATE_ID}>自定义文本</Option>
                      {bootstrap.templates.map((template) => <Option key={template.id} value={template.id}>{template.name}</Option>)}
                    </Dropdown>
                  </Field>
                  {selectedTemplate ? <div className="variable-form">{selectedTemplate.variables.length === 0 && <MessageBar intent="info"><MessageBarBody>此模板没有动态字段，可直接预览并发送。</MessageBarBody></MessageBar>}{selectedTemplate.variables.map((variable) => <Field key={variable.key} label={variable.label} required={variable.required}><Input value={variables[variable.key] ?? ""} placeholder={variable.placeholder || `请输入${variable.label}`} onChange={(_, data) => setVariables((old) => ({ ...old, [variable.key]: data.value }))} /></Field>)}</div> : <Field label="自定义正文" required><Textarea rows={5} resize="vertical" value={customText} maxLength={1000} onChange={(_, data) => setCustomText(data.value)} placeholder="请输入需要在教室中播报和显示的内容…" /><Text size={200} className="character-count">{customText.length}/1000</Text></Field>}
                </Card>

                <Card className="work-card severity-card">
                  <div className="step-heading"><span className="step-number">3</span><div><Text weight="semibold" size={500}>选择事件权重</Text><Text className="muted-text">颜色与教室端强提醒波纹一致</Text></div></div>
                  <RadioGroup value={severity} onChange={(_, data) => setSeverity(data.value as Severity)} className="severity-grid">{(Object.keys(severityMeta) as Severity[]).map((item) => { const meta = severityMeta[item]; return <label className={`severity-option severity-${item} ${severity === item ? "selected" : ""}`} key={item}><Radio value={item} /><span className="severity-swatch" /><span><strong>{meta.label}</strong><small>{meta.description}</small></span></label>; })}</RadioGroup>
                </Card>
              </div>

              <aside className="preview-column">
                <Card className={`preview-card severity-${severity}`}>
                  <div className="preview-header"><div><Text weight="semibold" size={500}>发送前确认</Text><Text className="muted-text">教室端最终正文预览</Text></div><SeverityBadge severity={severity} /></div>
                  <div className="preview-screen"><div className="preview-wave" /><div className="preview-label"><Alert24Regular />{severityMeta[severity].label}提醒</div><p>{bodyText || "叫号内容将显示在这里"}</p><span className="preview-sender">{selectedSenderName}</span></div>
                  <div className="preview-summary"><div><Text className="muted-text">目标教室</Text><Text weight="semibold">{selectedDeviceList.length ? selectedDeviceList.map((device) => device.name).join("、") : "尚未选择"}</Text></div><div><Text className="muted-text">消息长度</Text><Text weight="semibold">{bodyText.length} 字</Text></div></div>
                  {sendDisabledReason && <div className="validation-hint"><Info24Regular /><span>{sendDisabledReason}</span></div>}
                  <Button appearance="primary" size="large" icon={<Send24Regular />} disabled={Boolean(sendDisabledReason) || sending} onClick={requestSend}>{sending ? "正在发送…" : severity === "immediate" ? "确认并立即执行" : "发送叫号"}</Button>
                  <Text size={200} className="send-footnote">发送后以教室端回执为准；离线不会显示为投递成功。</Text>
                </Card>
                {sendResult && <Card className="receipt-card"><div className="receipt-title"><CheckmarkCircle24Regular /><Text weight="semibold">服务器已接受</Text></div>{(sendResult.eventId || sendResult.id) && <Text size={200} className="muted-text">事件编号：{sendResult.eventId || sendResult.id}</Text>}{sendResult.status && <StatusBadge status={sendResult.status} />}{sendResult.deliveries?.map((delivery, index) => <div className="receipt-delivery" key={`${delivery.deviceId}-${index}`}><span>{delivery.deviceName}</span><StatusBadge status={delivery.status} /></div>)}<Button appearance="subtle" size="small" onClick={() => setActiveView("history")}>查看完整投递记录</Button></Card>}
              </aside>
            </div>
          </section>
        )}

        {activeView === "history" && <HistoryPanel records={history} loading={historyLoading} error={historyError} onRefresh={() => void loadHistory()} />}
        {activeView === "admin" && bootstrap.isLocalAdmin && <AdminPanel bootstrap={bootstrap} onRefresh={async () => { await loadBootstrap(true); }} onNotice={setNotice} />}
      </main>

      <nav className="mobile-nav" aria-label="主导航"><button className={activeView === "send" ? "active" : ""} onClick={() => setActiveView("send")}><Send24Regular /><span>叫号</span></button><button className={activeView === "history" ? "active" : ""} onClick={() => setActiveView("history")}><History24Regular /><span>记录</span></button>{bootstrap.isLocalAdmin && <button className={activeView === "admin" ? "active" : ""} onClick={() => setActiveView("admin")}><Settings24Regular /><span>管理</span></button>}<button onClick={openIdentityPicker}><People24Regular /><span>身份</span></button></nav>

      <IdentityDialog open={!identity.ready} senders={bootstrap.senders} onChoose={chooseIdentity} />
      <Dialog open={immediateConfirmOpen} onOpenChange={(_, data) => !data.open && setImmediateConfirmOpen(false)}>
        <DialogSurface>
          <DialogBody>
            <DialogTitle><span className="danger-dialog-title"><Warning24Regular />确认发送“立即执行”叫号</span></DialogTitle>
            <DialogContent><p>该消息会使用红色最强提醒，并优先于本插件的其他叫号。请再次核对：</p><dl className="confirm-summary"><div><dt>目标</dt><dd>{selectedDeviceList.map((device) => device.name).join("、")}</dd></div><div><dt>身份</dt><dd>{selectedSenderName}</dd></div><div><dt>正文</dt><dd>{bodyText}</dd></div></dl></DialogContent>
            <DialogActions><Button appearance="secondary" onClick={() => setImmediateConfirmOpen(false)}>返回检查</Button><Button appearance="primary" className="danger-button" icon={<Send24Regular />} disabled={sending} onClick={() => void sendAnnouncement()}>{sending ? "正在发送…" : "确认，立即执行"}</Button></DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </div>
  );
}
