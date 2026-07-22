export type Severity = "normal" | "important" | "urgent" | "immediate";

export interface Device {
  id: string;
  name: string;
  host?: string;
  ip?: string;
  port?: number;
  online: boolean;
  paired: boolean;
  lastSeen?: string;
  status?: string;
}

export interface Sender {
  id: string;
  name: string;
}

export interface TemplateVariable {
  key: string;
  label: string;
  required: boolean;
  placeholder?: string;
  defaultValue?: string;
}

export interface AnnouncementTemplate {
  id: string;
  name: string;
  content: string;
  description?: string;
  defaultSeverity: Severity;
  variables: TemplateVariable[];
}

export interface ServerInfo {
  name?: string;
  version?: string;
  port?: number;
  addresses: string[];
  startedAt?: string;
}

export interface BootstrapData {
  isLocalAdmin: boolean;
  devices: Device[];
  senders: Sender[];
  templates: AnnouncementTemplate[];
  serverInfo?: ServerInfo;
}

export interface DeliveryState {
  deviceId?: string;
  deviceName: string;
  status: string;
  detail?: string;
  updatedAt?: string;
}

export interface HistoryRecord {
  id: string;
  createdAt: string;
  senderName?: string;
  severity: Severity;
  bodyText: string;
  status?: string;
  deliveries: DeliveryState[];
}

export interface AnnouncementResponse {
  eventId?: string;
  id?: string;
  status?: string;
  message?: string;
  deliveries?: DeliveryState[];
}

export interface IdentitySession {
  ready: boolean;
  senderId: string | null;
  anonymous: boolean;
  lastActivity: number;
}

export const severityMeta: Record<
  Severity,
  { label: string; color: string; description: string }
> = {
  normal: {
    label: "一般",
    color: "#1a7f37",
    description: "绿色提醒·按顺序播放",
  },
  important: {
    label: "重要",
    color: "#1769c2",
    description: "蓝色提醒·优先于一般事件",
  },
  urgent: {
    label: "紧急",
    color: "#b78103",
    description: "黄色强提醒·插入普通队列前部",
  },
  immediate: {
    label: "立即执行",
    color: "#c42b1c",
    description: "红色最强提醒·发送前需二次确认",
  },
};
