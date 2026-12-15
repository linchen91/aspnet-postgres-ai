export interface AppConfig {
  apiBaseUrl: string;
  appTitle: string;
}

export interface User {
  id: number;
  account: string;
  name: string | null;
  email: string | null;
  isActive: boolean;
  roleId: number;
  createdDate: string;
  updatedDate: string;
}

export interface UserForm {
  id: number | null;
  account: string;
  pwd: string;
  name: string;
  email: string;
  roleId: number;
  isActive: boolean;
}

export interface UserCreate {
  account: string;
  pwd?: string;
  name?: string;
  email?: string;
  roleId?: number;
  isActive?: boolean;
}

export interface UserUpdate {
  account?: string;
  pwd?: string;
  name?: string;
  email?: string;
  roleId?: number;
  isActive?: boolean;
}

export interface Device {
  id: number;
  code: string;
  name: string | null;
  deviceType: string | null;
  params: string | null;
  lat: number | null;
  lng: number | null;
  isActive: boolean;
  status: string | null;
  createdDate: string;
  updatedDate: string;
}

export interface DeviceForm {
  id: number | null;
  code: string;
  name: string;
  deviceType: string;
  params: string;
  lat: string;
  lng: string;
  isActive: boolean;
  status: string;
}

export interface DeviceSave {
  code: string;
  name?: string | null;
  deviceType?: string | null;
  params?: string | null;
  lat?: number | null;
  lng?: number | null;
  isActive?: boolean | null;
  status?: string | null;
}

export interface Role {
  id: number;
  name: string;
  devices: Device[];
  createdDate: string;
  updatedDate: string;
}

export interface RoleForm {
  id: number | null;
  name: string;
  deviceIds: number[];
}

export interface RoleSave {
  name: string;
  deviceIds: number[];
}

export interface DeviceEvent {
  deviceId: string;
  deviceName: string;
  status: string;
  type: string;
  eventTime: string;
}

export interface NewsMessage {
  id: string;
  category: string;
  category_id: string;
  headline: string;
  description: string;
  time: string;
  visualization: string;
  both_directions: boolean;
  lat: number;
  lon: number;
}

export interface NewsResponse {
  messages: NewsMessage[];
  summary: string;
  timestamp: string;
}

export interface LoginResponse {
  accessToken: string;
  tokenType: string;
  user: User | null;
}
