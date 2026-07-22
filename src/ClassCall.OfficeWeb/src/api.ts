import type {
  AnnouncementResponse,
  AnnouncementTemplate,
  BootstrapData,
  DeliveryState,
  Device,
  HistoryRecord,
  Sender,
  ServerInfo,
  Severity,
  TemplateVariable,
} from "./types";

type UnknownRecord = Record<string, unknown>;

function asRecord(value: unknown): UnknownRecord {
  return value && typeof value === "object" ? (value as UnknownRecord) : {};
}

function read(record: UnknownRecord, ...keys: string[]): unknown {
  for (const key of keys) {
    if (record[key] !== undefined && record[key] !== null) return record[key];
  }
  return undefined;
}

function textValue(value: unknown, fallback = ""): string {
  return typeof value === "string" || typeof value === "number"
    ? String(value)
    : fallback;
}

function booleanValue(value: unknown, fallback = false): boolean {
  if (typeof value === "boolean") return value;
  if (value === "true" || value === 1) return true;
  if (value === "false" || value === 0) return false;
  return fallback;
}

function arrayValue(value: unknown): unknown[] {
  return Array.isArray(value) ? value : [];
}

function normalizeDevice(value: unknown): Device {
  const item = asRecord(value);
  const host = textValue(read(item, "host", "Host")) || undefined;
  const ip = textValue(read(item, "ip", "Ip", "address", "Address")) || host;
  const portRaw = read(item, "port", "Port");
  const port = Number.isFinite(Number(portRaw)) ? Number(portRaw) : undefined;

  return {
    id: textValue(read(item, "id", "Id", "deviceId", "DeviceId")),
    name: textValue(read(item, "name", "Name", "deviceName", "DeviceName"), "未命名教室"),
    host,
    ip,
    port,
    online: booleanValue(read(item, "online", "Online", "isOnline", "IsOnline")),
    paired: booleanValue(read(item, "paired", "Paired", "isPaired", "IsPaired")),
    lastSeen: textValue(read(item, "lastSeen", "LastSeen", "lastSeenAt", "LastSeenAt", "lastSeenUtc", "LastSeenUtc")) || undefined,
    status: textValue(read(item, "status", "Status", "lastError", "LastError")) || undefined,
  };
}

function normalizeSender(value: unknown): Sender {
  const item = asRecord(value);
  return {
    id: textValue(read(item, "id", "Id", "senderId", "SenderId")),
    name: textValue(read(item, "name", "Name", "displayName", "DisplayName"), "未命名身份"),
  };
}

function extractPlaceholderKeys(content: string): string[] {
  const keys = new Set<string>();
  for (const match of content.matchAll(/\{([^{}]+)\}/g)) {
    const key = match[1].trim();
    if (key) keys.add(key);
  }
  return [...keys];
}

function normalizeVariable(value: unknown): TemplateVariable {
  if (typeof value === "string") {
    return { key: value, label: value, required: true };
  }
  const item = asRecord(value);
  const key = textValue(read(item, "key", "Key", "name", "Name"));
  return {
    key,
    label: textValue(read(item, "label", "Label", "displayName", "DisplayName"), key),
    required: booleanValue(read(item, "required", "Required", "isRequired", "IsRequired"), true),
    placeholder: textValue(read(item, "placeholder", "Placeholder")) || undefined,
    defaultValue: textValue(read(item, "defaultValue", "DefaultValue")) || undefined,
  };
}

function normalizeTemplate(value: unknown): AnnouncementTemplate {
  const item = asRecord(value);
  const content = textValue(
    read(item, "content", "Content", "text", "Text", "bodyText", "BodyText", "templateText", "TemplateText", "pattern", "Pattern"),
  );
  const explicitVariables = arrayValue(read(item, "variables", "Variables"))
    .map(normalizeVariable)
    .filter((variable) => variable.key);
  const existingKeys = new Set(explicitVariables.map((variable) => variable.key));
  const inferredVariables = extractPlaceholderKeys(content)
    .filter((key) => !existingKeys.has(key))
    .map((key) => ({ key, label: key, required: true }));

  return {
    id: textValue(read(item, "id", "Id", "templateId", "TemplateId")),
    name: textValue(read(item, "name", "Name"), "未命名模板"),
    content,
    description: textValue(read(item, "description", "Description")) || undefined,
    defaultSeverity: normalizeSeverity(read(item, "defaultSeverity", "DefaultSeverity")),
    variables: [...explicitVariables, ...inferredVariables],
  };
}

function normalizeServerInfo(value: unknown): ServerInfo | undefined {
  const item = asRecord(value);
  if (Object.keys(item).length === 0) return undefined;
  const addresses = [
    ...arrayValue(read(item, "addresses", "Addresses", "lanUrls", "LanUrls")),
    read(item, "localUrl", "LocalUrl"),
  ]
    .map((entry) => textValue(entry))
    .filter(Boolean);

  return {
    name: textValue(read(item, "name", "Name")) || undefined,
    version: textValue(read(item, "version", "Version")) || undefined,
    port: Number.isFinite(Number(read(item, "port", "Port")))
      ? Number(read(item, "port", "Port"))
      : undefined,
    addresses: [...new Set(addresses)],
    startedAt: textValue(read(item, "startedAt", "StartedAt")) || undefined,
  };
}

function normalizeSeverity(value: unknown): Severity {
  const normalized = textValue(value, "normal").toLowerCase();
  const aliases: Record<string, Severity> = {
    normal: "normal",
    general: "normal",
    "0": "normal",
    "一般": "normal",
    important: "important",
    "1": "important",
    "重要": "important",
    urgent: "urgent",
    emergency: "urgent",
    "2": "urgent",
    "紧急": "urgent",
    immediate: "immediate",
    "3": "immediate",
    "立即执行": "immediate",
  };
  return aliases[normalized] ?? "normal";
}

function normalizeDelivery(value: unknown): DeliveryState {
  const item = asRecord(value);
  return {
    deviceId: textValue(read(item, "deviceId", "DeviceId", "id", "Id")) || undefined,
    deviceName: textValue(read(item, "deviceName", "DeviceName", "name", "Name"), "未知设备"),
    status: textValue(read(item, "status", "Status"), "unknown"),
    detail: textValue(read(item, "detail", "Detail", "message", "Message", "error", "Error")) || undefined,
    updatedAt: textValue(read(item, "updatedAt", "UpdatedAt", "updatedUtc", "UpdatedUtc")) || undefined,
  };
}

function normalizeHistoryRecord(value: unknown): HistoryRecord {
  const item = asRecord(value);
  const deliveries = arrayValue(read(item, "deliveries", "Deliveries", "targets", "Targets"))
    .map(normalizeDelivery);
  return {
    id: textValue(read(item, "id", "Id", "eventId", "EventId")),
    createdAt: textValue(read(item, "createdAt", "CreatedAt", "sentAt", "SentAt"), new Date().toISOString()),
    senderName: textValue(read(item, "senderName", "SenderName", "sender", "Sender")) || undefined,
    severity: normalizeSeverity(read(item, "severity", "Severity", "weight", "Weight")),
    bodyText: textValue(read(item, "bodyText", "BodyText", "text", "Text")),
    status: textValue(read(item, "status", "Status")) || undefined,
    deliveries,
  };
}

export class ApiError extends Error {
  status: number;

  constructor(message: string, status: number) {
    super(message);
    this.name = "ApiError";
    this.status = status;
  }
}

export async function apiRequest<T>(path: string, init?: RequestInit): Promise<T> {
  const headers = new Headers(init?.headers);
  if (init?.body && !headers.has("Content-Type")) headers.set("Content-Type", "application/json");
  headers.set("Accept", "application/json");

  const response = await fetch(path, { ...init, headers, credentials: "same-origin" });
  const contentType = response.headers.get("content-type") ?? "";
  const body: unknown = contentType.includes("application/json")
    ? await response.json().catch(() => null)
    : await response.text().catch(() => "");

  if (!response.ok) {
    const item = asRecord(body);
    const message = textValue(read(item, "message", "Message", "error", "Error")) ||
      (typeof body === "string" && body.trim()) ||
      `请求失败（${response.status}）`;
    throw new ApiError(message, response.status);
  }

  return body as T;
}

export async function getBootstrap(): Promise<BootstrapData> {
  const raw = asRecord(await apiRequest<unknown>("/api/bootstrap"));
  return {
    isLocalAdmin: booleanValue(read(raw, "isLocalAdmin", "IsLocalAdmin")),
    devices: arrayValue(read(raw, "devices", "Devices")).map(normalizeDevice).filter((item) => item.id),
    senders: arrayValue(read(raw, "senders", "Senders")).map(normalizeSender).filter((item) => item.id),
    templates: arrayValue(read(raw, "templates", "Templates")).map(normalizeTemplate).filter((item) => item.id),
    serverInfo: normalizeServerInfo(read(raw, "serverInfo", "ServerInfo")),
  };
}

export async function getHistory(): Promise<HistoryRecord[]> {
  const raw = await apiRequest<unknown>("/api/history");
  const container = asRecord(raw);
  const items = Array.isArray(raw) ? raw : read(container, "items", "Items", "history", "History");
  return arrayValue(items).map(normalizeHistoryRecord);
}

export function normalizeAnnouncementResponse(value: unknown): AnnouncementResponse {
  const item = asRecord(value);
  return {
    eventId: textValue(read(item, "eventId", "EventId")) || undefined,
    id: textValue(read(item, "id", "Id")) || undefined,
    status: textValue(read(item, "status", "Status")) || undefined,
    message: textValue(read(item, "message", "Message")) || undefined,
    deliveries: arrayValue(read(item, "deliveries", "Deliveries")).map(normalizeDelivery),
  };
}

export async function mutateAdmin(path: string, method: string, body?: unknown): Promise<void> {
  await apiRequest(path, {
    method,
    body: body === undefined ? undefined : JSON.stringify(body),
  });
}
