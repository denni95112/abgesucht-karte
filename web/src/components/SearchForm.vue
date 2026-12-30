<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue';
import { Conflict, get, put, type DrawnArea, type Mission, type Options, type Point, type Search, type SearchInput, type Watching } from '../api';
import { message, moment, size } from '../text';

/** open: the search that is changed, null for a new one. offset: clock of the server minus the one of this device, seconds */
const props = defineProps<{ options: Options; corners: Point[]; corner: number; open: Search | null; offset: number }>();
const emit = defineEmits<{ saved: []; conflict: [text: string]; corners: [corners: Point[], showAll?: boolean]; section: [] }>();

const AGO = [{ minutes: 0, name: 'jetzt' }, { minutes: 15, name: '15 min' }, { minutes: 30, name: '30 min' }, { minutes: 60, name: '1 h' }];
const SIDES = [50, 100, 200, 400];
const WATCHING: { id: Watching; name: string }[] = [{ id: 'thermal', name: 'Wärmebild' }, { id: 'visible', name: 'Tageslicht' }, { id: 'both', name: 'beide' }];

const input: SearchInput | null = props.open?.input ?? null;
const now = () => Date.now() / 1000 + props.offset;
/** For datetime-local, in the time zone of the device */
const written = (seconds: number) => new Date(seconds * 1000 - new Date(seconds * 1000).getTimezoneOffset() * 60000).toISOString().slice(0, 16);
/** since null: from the moment of the start */
const form = reactive({ name: input?.name ?? '', since: input?.since ?? null as number | null, watching: input?.watching ?? 'thermal' as Watching, side: input?.side ?? 100, isStrict: (input?.needed ?? 0) > 0.7, isTurned: input ? input.angle !== 0 : true });
const minutes = ref(input ? -1 : 0);
const problem = ref('');
const busy = ref(false);

const local = computed({
    get: () => (form.since === null ? '' : written(form.since)),
    set: text => {
        const time = new Date(text).getTime() / 1000;
        [form.since, minutes.value] = [Number.isFinite(time) ? time : null, Number.isFinite(time) ? -1 : 0];
    }
});
function ago(value: number) {
    [minutes.value, form.since] = [value, value ? Math.floor((now() - value * 60) / 60) * 60 : null];
}

/** Metres to the east and north of the first corner */
const metres = computed(() => props.corners.map(([latitude, longitude]) => {
    const [south, west] = props.corners[0]!;
    return { x: (longitude - west) * 111320 * Math.cos(south * Math.PI / 180), y: (latitude - south) * 111195 };
}));
const areaSize = computed(() => Math.abs(metres.value.reduce((sum, point, i, all) => sum + point.x * all[(i + 1) % all.length]!.y - all[(i + 1) % all.length]!.x * point.y, 0)) / 2);
/** Along the longest side, so that few fields are cut off. Between -45 and 45 degrees */
const longest = computed(() => {
    let [best, angle] = [0, 0];
    metres.value.forEach((point, i, all) => {
        const next = all[(i + 1) % all.length]!;
        const length = Math.hypot(next.x - point.x, next.y - point.y);
        if (length > best) [best, angle] = [length, Math.atan2(next.x - point.x, next.y - point.y) * 180 / Math.PI];
    });
    return Math.round(((angle + 45) % 90 + 90) % 90 - 45);
});
const angle = computed(() => (form.isTurned ? longest.value : 0));

// ---- Somebody has already drawn the area in UAV-BOS ----
const isTaking = ref(false);
const missions = ref<Mission[] | null>(null);
const mission = ref('');
const areas = ref<DrawnArea[] | null>(null);
const takeProblem = ref('');
async function load(run: () => Promise<void>) {
    takeProblem.value = '';
    try {
        await run();
    } catch (error) {
        takeProblem.value = message(error);
    }
}
function openTaking() {
    [isTaking.value, missions.value, areas.value, mission.value] = [true, null, null, ''];
    void load(async () => {
        missions.value = await get<Mission[]>('/missions');
        if (missions.value.length === 1) mission.value = missions.value[0]!.id;
    });
}
watch(mission, id => {
    areas.value = null;
    if (id) void load(async () => {
        const answer = await get<DrawnArea[]>(`/areas?mission=${encodeURIComponent(id)}`);
        if (mission.value === id) areas.value = answer;
    });
});
function takeArea(area: DrawnArea) {
    if (!form.name) form.name = area.name.slice(0, 80);
    emit('corners', area.ring, true);
    isTaking.value = false;
}

async function submit() {
    if (props.corners.length === 1 || props.corners.length === 2) {
        problem.value = 'Tippe mindestens drei Ecken an, oder lösche sie.';
        return;
    }
    busy.value = true;
    problem.value = '';
    try {
        await put('/search', {
            id: props.open?.id ?? null, version: props.open?.version ?? null, name: form.name, since: form.since, watching: form.watching, needed: form.isStrict ? 0.8 : 0.63,
            area: props.corners.length ? props.corners : null, side: form.side, angle: angle.value
        });
        emit('saved');
    } catch (error) {
        if (error instanceof Conflict) emit('conflict', error.message);
        else problem.value = message(error);
    } finally {
        busy.value = false;
    }
}
</script>

<template>
    <form class="card pad stack" @submit.prevent="submit">
        <h1>{{ open ? 'Angaben ändern' : 'Neue Suche' }}</h1>
        <div class="field">
            <span class="label">1. Suchgebiet</span>
            <p class="note" role="status">
                <template v-if="!corners.length">Tippe die Ecken nacheinander auf der Karte an.</template>
                <template v-else-if="corners.length < 3">Noch {{ 3 - corners.length }} {{ corners.length === 2 ? 'Ecke' : 'Ecken' }}. Falsch gesetzte Ecken kannst du ziehen oder antippen und löschen.</template>
                <template v-else>{{ corners.length }} Ecken, {{ size(areaSize) }}. Ecken kannst du ziehen oder antippen und löschen. Ein Tipp auf eine Linie setzt dort eine neue.</template>
            </p>
            <div class="actions">
                <button v-if="corners.length" type="button" class="btn btn-small" @click="emit('corners', corners.filter((_, i) => i !== corner))">Ecke {{ corner + 1 }} löschen</button>
                <button v-if="corners.length" type="button" class="btn btn-small" @click="emit('corners', [])">Alle löschen</button>
                <button v-else type="button" class="btn btn-small" @click="emit('section')">Kartenausschnitt nehmen</button>
                <button v-if="!corners.length && !isTaking" type="button" class="btn btn-small" @click="openTaking">Aus UAV-BOS nehmen</button>
                <button v-if="options.example && !corners.length" type="button" class="btn btn-small" @click="emit('corners', options.example!, true)">Beispiel nehmen</button>
            </div>
            <div v-if="isTaking && !corners.length" class="taking">
                <p v-if="takeProblem" class="note note-stop" role="alert">{{ takeProblem }}</p>
                <p v-else-if="!missions || (mission && !areas)" class="hint">Wird geladen…</p>
                <p v-else-if="!missions.length" class="note">Es läuft keine Mission.</p>
                <select v-if="missions && missions.length > 1" v-model="mission" aria-label="Mission"><option value="" disabled>Mission wählen</option><option v-for="item in missions" :key="item.id" :value="item.id">{{ item.name }}</option></select>
                <p v-if="areas && !areas.length" class="note">In dieser Mission ist keine Fläche gezeichnet.</p>
                <button v-for="(area, i) in areas ?? []" :key="i" type="button" class="gap" @click="takeArea(area)"><strong>{{ area.name }}</strong><span>{{ size(area.size) }}</span></button>
                <button type="button" class="link" @click="isTaking = false">Doch selbst antippen</button>
            </div>
            <p v-if="!corners.length" class="hint">Ohne Gebiet zeigt die Karte nur, was gesehen wurde, aber keine Lücken.</p>
            <p v-if="open?.area?.ticked" class="hint">Was zu Fuß abgesucht wurde, bleibt abgehakt, auch wenn die Felder danach anders liegen.</p>
        </div>
        <div class="field">
            <span class="label">2. Seit wann zählt es?</span>
            <div class="choice ago"><button v-for="item in AGO" :key="item.minutes" type="button" class="chip" :aria-pressed="minutes === item.minutes" @click="ago(item.minutes)">{{ item.name }}</button></div>
            <input v-model="local" type="datetime-local" aria-label="Tag und Uhrzeit">
            <p class="hint">{{ form.since === null ? 'Ab dem Start. Was vorher geflogen wurde, zählt nicht.' : `Seit ${moment(form.since)}. Was seitdem geflogen wurde, wird nachgeladen.` }}</p>
        </div>
        <div class="field">
            <span class="label">3. Welches Bild seht ihr an?</span>
            <div class="choice"><button v-for="item in WATCHING" :key="item.id" type="button" class="chip" :aria-pressed="form.watching === item.id" @click="form.watching = item.id">{{ item.name }}</button></div>
            <p v-if="form.watching === 'both'" class="hint">Nur wählen, wenn wirklich beide Bilder beobachtet werden.</p>
        </div>
        <details>
            <summary>Genauer: Felder, Strenge, Name</summary>
            <div class="stack">
                <div class="field">
                    <span class="label">Seitenlänge der Felder</span>
                    <div class="choice ago"><button v-for="side in SIDES" :key="side" type="button" class="chip" :aria-pressed="form.side === side" @click="form.side = side">{{ side }} m</button></div>
                </div>
                <label class="check"><input v-model="form.isTurned" type="checkbox"> Felder an der längsten Seite ausrichten</label>
                <label class="check"><input v-model="form.isStrict" type="checkbox"> Streng: Es zählt erst nach 8 statt 5 Sekunden</label>
                <div class="field"><label for="name">Name der Suche</label><input id="name" v-model="form.name" type="text" maxlength="80"></div>
            </div>
        </details>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        <button type="submit" class="btn btn-primary btn-big" :disabled="busy">{{ open ? 'Übernehmen' : 'Suche starten' }}</button>
        <slot />
    </form>
</template>
