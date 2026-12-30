<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue';
import { useRouter } from 'vue-router';
import { get, post, put, type Settings } from '../api';
import SiteFooter from '../components/SiteFooter.vue';
import UpdateCard from '../components/UpdateCard.vue';
import { session } from '../session';
import { message } from '../text';

const router = useRouter();
const settings = ref<Settings | null>(null);
const problem = ref('');
const uavBos = reactive({ url: '', key: '' });
const password = reactive({ old: '', next: '' });
type Status = { text: string; ok: boolean } | null;
const status = reactive<Record<'uavBos' | 'password', Status>>({ uavBos: null, password: null });

async function load() {
    try {
        const now = await get<Settings>('/settings');
        settings.value = now;
        uavBos.url = now.uavBosUrl;
    } catch (error) {
        problem.value = message(error);
    }
}
onMounted(load);

async function save(part: keyof typeof status, run: () => Promise<Status>) {
    status[part] = { text: 'Wird gespeichert…', ok: true };
    try {
        status[part] = await run();
    } catch (error) {
        status[part] = { text: message(error), ok: false };
    }
}
const saveUavBos = () => save('uavBos', async () => {
    await put('/connection', { url: uavBos.url, key: uavBos.key });
    uavBos.key = '';
    settings.value = await get<Settings>('/settings');
    return { ...await post<{ text: string }>('/connection/test'), ok: true };
});
const savePassword = () => save('password', async () => {
    await put('/password', { current: password.old, password: password.next });
    Object.assign(password, { old: '', next: '' });
    return { text: 'Das neue Passwort gilt ab jetzt auf allen Geräten.', ok: true };
});
async function logout() {
    await post('/logout').catch(() => {});
    session.loggedIn = false;
    await router.push('/anmelden');
}
</script>

<template>
    <main class="page settings">
        <h1>Einstellungen</h1>
        <UpdateCard />
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        <template v-if="settings">
            <form v-if="!session.demo" class="card pad stack" @submit.prevent="saveUavBos">
                <h2>UAV-BOS</h2>
                <p class="sub">Von hier kommen Position und Blickrichtung der Drohnen. Der Key braucht devices:read und telemetry:read. Um Felder und Gesehenes in eine Mission zu zeichnen, zusätzlich missions:read und map_elements:write.</p>
                <div class="field"><label for="uavbos-url">Adresse der API</label><input id="uavbos-url" v-model="uavBos.url" type="text" placeholder="https://customer-api.uav-bos.de" autocomplete="off"></div>
                <div class="field"><label for="uavbos-key">API-Key</label><input id="uavbos-key" v-model="uavBos.key" type="password" autocomplete="off" :placeholder="settings.hasUavBosKey ? 'eingetragen' : ''"></div>
                <div><button type="submit" class="btn btn-primary">Speichern und prüfen</button></div>
                <p v-if="status.uavBos" :class="status.uavBos.ok ? 'hint' : 'note note-stop'" role="status">{{ status.uavBos.text }}</p>
            </form>
            <form v-if="!session.demo" class="card pad stack" @submit.prevent="savePassword">
                <h2>Passwort</h2>
                <div class="cols">
                    <div class="field"><label for="old">Bisheriges Passwort</label><input id="old" v-model="password.old" type="password" autocomplete="current-password" required></div>
                    <div class="field"><label for="next">Neues Passwort</label><input id="next" v-model="password.next" type="password" autocomplete="new-password" minlength="8" required></div>
                </div>
                <div class="actions"><button type="submit" class="btn">Ändern</button><button type="button" class="btn" @click="logout">Abmelden</button></div>
                <p v-if="status.password" :class="status.password.ok ? 'hint' : 'note note-stop'" role="status">{{ status.password.text }}</p>
            </form>
        </template>
        <p v-if="session.demo" class="card pad">In der Vorführung gibt es nichts einzustellen: Die Drohnen sind erfunden, nach UAV-BOS geht nichts.</p>
        <p class="hint">Abgesucht-Karte {{ session.version }}. Karte: © OpenStreetMap-Mitwirkende. Höhendaten für Bäume und Gebäude: LGLN, <a href="https://creativecommons.org/licenses/by/4.0/deed.de" target="_blank" rel="noopener">CC BY 4.0</a>, daraus berechnet.</p>
    </main>
    <SiteFooter />
</template>
