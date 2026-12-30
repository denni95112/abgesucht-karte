// Data of the server. Times in seconds since 1970, places as [latitude, longitude]

export type Point = [number, number];
export interface Session { version: string; demo: boolean; setUp: boolean; loggedIn: boolean; hasUpdate: boolean }
export interface Choice { id: string; name: string }
/** example: search area of the demo */
export interface Options { now: number; example: Point[] | null }
export type Watching = 'thermal' | 'visible' | 'both';
export interface SearchInput { name: string; since: number; watching: Watching; needed: number; area: Point[] | null; side: number; angle: number }
/** Parts from 0 to 1. ticked: on foot, not by a camera. hidden: trees and houses, nobody was there. full: the drones have nothing more to do here. done: ticked by hand */
export interface Field { name: string; ring: Point[]; seen: number; ticked: number; faint: number; hidden: number; last: number | null; full: boolean; done: boolean; note: string }
export interface Gap { place: Point; size: number; fields: string[]; rings: Point[][] }
/** hidden: under trees and houses. rest: open in pieces too small for the list, square metres. note: what is not known about them */
export interface Area { ring: Point[]; size: number; seen: number; ticked: number; faint: number; hidden: number; note: string | null; last: number | null; fields: Field[]; gaps: Gap[]; gapCount: number; rest: number }
/** views: what it sees right now, one outline per lens */
export interface Drone {
    id: string; name: string; model: string; place: Point | null; heading: number | null; height: number | null; views: Point[][]; counts: boolean; isGood: boolean; text: string; age: number | null; isOut: boolean;
}
/** What stands in UAV-BOS. mission is empty if none is chosen any more */
export interface Drawing { mission: string; name: string; fields: boolean; seen: boolean; text: string; failed: boolean; left: string | null }
/** bounds: south, west, north, east */
export interface Search {
    id: number; version: number; input: SearchInput; now: number; endedAt: number | null; area: Area | null; picture: { version: string; bounds: [number, number, number, number] } | null; drones: Drone[]; seenArea: number; problem: string | null; isLoading: boolean; drawing: Drawing | null;
}
export interface Spot { level: 'none' | 'faint' | 'seen' | 'hidden'; chance: number; seconds: number; passes: number; directions: number; last: number | null; text: string }
export interface Mission { id: string; name: string }
/** An area that somebody has drawn in UAV-BOS */
export interface DrawnArea { name: string; size: number; ring: Point[] }
export interface Settings { uavBosUrl: string; hasUavBosKey: boolean }

/** Somebody else has changed or ended the search in the meantime */
export class Conflict extends Error {}

let onLogout = () => {};
export function setLogoutHandler(handler: () => void) { onLogout = handler; }

/** Throws an Error with a text for the user */
export async function request<T = void>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown): Promise<T> {
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), 20000);
    let response: Response;
    let text: string;
    try {
        response = await fetch(`/api${path}`, {
            method, signal: abort.signal, cache: 'no-store', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'abgesucht' },
            ...(body === undefined ? {} : { body: JSON.stringify(body) })
        });
        text = await response.text();
    } catch {
        throw new Error('Keine Verbindung zum Server.');
    } finally {
        clearTimeout(timer);
    }
    let data: unknown = null;
    try { data = text ? JSON.parse(text) : null; } catch { /* handled below */ }
    if (response.ok) return data as T;
    if (response.status === 401) onLogout();
    if (response.status === 409) throw new Conflict((data as { error?: string } | null)?.error ?? 'Jemand anderes war schneller.');
    throw new Error((data as { error?: string } | null)?.error ?? `Der Server meldet einen Fehler (${response.status}).`);
}
export const get = <T>(path: string) => request<T>('GET', path);
export const post = <T = void>(path: string, body: unknown = {}) => request<T>('POST', path, body);
export const put = <T = void>(path: string, body: unknown = {}) => request<T>('PUT', path, body);
export const remove = (path: string) => request('DELETE', path);
