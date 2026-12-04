import { ApiError, read, write } from "./api";
import type { Role } from "./types";

export interface Profile {
  id: string;
  email: string;
  roles: Role[];
}

export async function getProfile(): Promise<Profile | null> {
  try {
    return await read<Profile>("/api/auth/me", undefined, false);
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null;
    throw error;
  }
}

export async function signIn(email: string, password: string): Promise<Profile> {
  return (await write("/api/auth/login", "POST", { email, password }, false)).json();
}

export async function signOut(): Promise<void> {
  try {
    await write("/api/auth/logout", "POST", undefined, false);
  } catch (error) {
    if (!(error instanceof ApiError && error.status === 401)) {
      throw error;
    }
  }
}
