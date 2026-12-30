<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, shallowRef, useTemplateRef, watch } from 'vue';
import { get, post, put, remove, type Drone, type Gap, type Options, type Point, type Search, type Spot } from '../api';
import AreaMap from '../components/AreaMap.vue';
import DrawCard from '../components/DrawCard.vue';
import FieldBox from '../components/FieldBox.vue';
import SearchForm from '../components/SearchForm.vue';
import { ago, clock, message, moment, percent, size } from '../text';

const GAPS = 5;
const PICTURES = { thermal: 'Wärmebild', visible: 'Tageslichtbild', both: 'Wärmebild und Tageslichtbild' };

const options = ref<Options | null>(null);
const search = shallowRef<Search | null>(null);
/** The search as it was when the form was opened. Whoever changed it in the meantime wins */
const opened = shallowRef<Search | null>(null);
const loaded = ref(false);
const form = ref<'' | 'new' | 'edit'>('');
const corners = shallowRef<Point[]>([]);
const chosen = ref('');
const gap = shallowRef<Gap | null>(null);
const allGaps = ref(false);
const spot = shallowRef<{ place: Point; answer: Spot | null } | null>(null);
const problem = ref('');
const news = ref('');
/** Typed for a field and not ticked yet, by its name */
const drafts = ref<Record<string, string>>({});
/** Chosen corner of the area that is being drawn */
const corner = ref(0);
/** The next search that appears was started here */
let isMine = false;
const ending = ref(false);
/** Clock of the server minus the one of this device, seconds */
const offset = ref(0);
const lastAnswer = ref(Date.now());
const time = ref(Date.now());
const side = useTemplateRef<HTMLElement>('side');
const mapBox = useTemplateRef<HTMLElement>('mapBox');
const notices = useTemplateRef<HTMLElement>('notices');
/** The notices stay at the top, so the map has to stop below them */
const under = ref(0);
const observer = new ResizeObserver(() => { under.value = notices.value?.offsetHeight ?? 0; });
watch(notices, box => {
    observer.disconnect();
    if (box) observer.observe(box); else under.value = 0;
});
const map = useTemplateRef<InstanceType<typeof AreaMap>>('map');
let timer = 0;
let isGone = false;

const isForm = computed(() => form.value !== '' || (loaded.value && !search.value));
const isEnded = computed(() => search.value?.endedAt != null);
const area = computed(() => search.value?.area ?? null);
const field = computed(() => area.value?.fields.find(item => item.name === chosen.value) ?? null);
const now = computed(() => search.value?.now ?? time.value / 1000);
const isOver = computed(() => (time.value - lastAnswer.value) / 1000 > 15 && search.value !== null);
const openFields = computed(() => area.value?.fields.filter(item => !item.done && !item.full).length ?? 0);
/** Ticked fields count as searched, the seen part stays what cameras have seen */
const ticked = computed(() => area.value?.fields.filter(item => item.done).length ?? 0);
/** Only drones that say something: those that fly or have flown in this search */
const drones = computed(() => search.value?.drones.filter(drone => drone.age !== null || drone.isOut) ?? []);
const idle = computed(() => (search.value?.drones.length ?? 0) - drones.value.length);
const isFlying = (drone: Drone) => drone.age !== null && drone.age < 30;
/** Only trees and houses are left: not finished, but nothing for a drone either */
const isForFeet = (item: { full: boolean; hidden: number; done: boolean }) => item.full && !item.done && item.hidden >= 0.05;
const feetFields = computed(() => area.value?.fields.filter(isForFeet).length ?? 0);
const fieldsLeft = computed(() => [openFields.value ? `${openFields.value} offen` : '', feetFields.value ? `${feetFields.value} nur noch zu Fuß` : ''].filter(Boolean).join(', '));
const state = (item: { done: boolean; seen: number; full: boolean; hidden: number }) => (item.done ? 'done' : isForFeet(item) ? 'feet' : item.full ? 'full' : item.seen < 0.1 ? 'none' : 'part');

function take(answer: Search | null) {
    const before = search.value;
    search.value = answer;
    loaded.value = true;
    if (!answer) return;
    offset.value = answer.now - Date.now() / 1000;
    if (before && before.id !== answer.id) {
        [chosen.value, gap.value, spot.value, news.value, ending.value] = ['', null, null, '', false];
        drafts.value = {};
        // Somebody has started another one while the form was open
        if (form.value && !isMine) {
            form.value = '';
            news.value = 'Auf einem anderen Gerät wurde eine neue Suche gestartet. Sie wird jetzt angezeigt.';
        }
    }
    if (form.value === 'edit' && opened.value && (answer.version !== opened.value.version || answer.endedAt !== null)) {
        form.value = '';
        news.value = answer.endedAt !== null ? 'Die Suche wurde auf einem anderen Gerät beendet.' : 'Jemand hat die Angaben inzwischen auf einem anderen Gerät geändert. Prüfe sie und trage deine Änderung noch einmal ein.';
    }
    // Other fields: the name means another place
    const frame = (view: Search | null) => JSON.stringify([view?.input.area, view?.input.side, view?.input.angle]);
    if (before && frame(before) !== frame(answer)) [chosen.value, drafts.value] = ['', {}];
    if (chosen.value && !answer.area?.fields.some(item => item.name === chosen.value)) chosen.value = '';
    if (gap.value) gap.value = sameGap(gap.value, answer.area?.gaps ?? []);
}
/** A gap changes with every flight. The same one lies at nearly the same place */
function sameGap(old: Gap, gaps: Gap[]): Gap | null {
    const away = (item: Gap) => Math.hypot(item.place[0] - old.place[0], (item.place[1] - old.place[1]) * 0.6) * 111195;
    const near = gaps.filter(item => away(item) < 60 || item.fields[0] === old.fields[0]).sort((a, b) => away(a) - away(b));
    return near[0] ?? null;
}
async function load() {
    try {
        take(await get<Search | null>('/search'));
        lastAnswer.value = Date.now();
        problem.value = '';
    } catch (error) {
        problem.value = message(error);
    }
}
async function tick() {
    await load();
    // The page can have been left while the answer was on its way
    if (!isGone) timer = window.setTimeout(tick, isEnded.value ? 10000 : 3000);
}
// Runs on while an answer is missing
const seconds = window.setInterval(() => { time.value = Date.now(); }, 1000);
onMounted(async () => {
    while (!options.value && !isGone) {
        try {
            const answer = await get<Options>('/options');
            offset.value = answer.now - Date.now() / 1000;
            options.value = answer;
        } catch (error) {
            problem.value = message(error);
            await new Promise(done => setTimeout(done, 3000));
        }
    }
    if (!isGone) void tick();
});
onBeforeUnmount(() => {
    isGone = true;
    clearTimeout(timer);
    clearInterval(seconds);
    observer.disconnect();
});

/** On a phone the page scrolls, on a wide screen only the column on the left */
const isNarrow = () => window.matchMedia('(max-width: 860px)').matches;
async function show(target: 'map' | 'side') {
    await nextTick();
    if (isNarrow()) (target === 'map' ? mapBox.value : side.value)?.scrollIntoView({ block: 'start', behavior: 'smooth' });
    else if (target === 'side') side.value?.scrollTo({ top: 0 });
}

function edit(kind: 'new' | 'edit') {
    corner.value = 0;
    corners.value = kind === 'edit' ? search.value?.input.area ?? [] : [];
    [opened.value, news.value, chosen.value, gap.value, spot.value] = [search.value, '', '', null, null];
    form.value = kind;
    void show('map');
}
async function setCorners(points: Point[], isFar = false) {
    // The one that was added or the last one
    if (points.length !== corners.value.length) corner.value = Math.max(0, points.length - 1);
    corners.value = points;
    if (!isFar) return;
    // It can lie somewhere else than what the map shows
    await nextTick();
    map.value?.showAll();
    void show('map');
}
async function saved() {
    // First the new result, then the form goes: never the old one in between
    [opened.value, isMine] = [null, true];
    await load();
    isMine = false;
    [form.value, ending.value] = ['', false];
    corners.value = [];
    void show('map');
}
async function conflict(text: string) {
    [form.value, opened.value] = ['', null];
    await load();
    news.value = text;
}
function cancel() {
    [form.value, opened.value, corners.value] = ['', null, []];
}
async function run(action: () => Promise<unknown>) {
    try {
        await action();
        await load();
    } catch (error) {
        const text = message(error);
        await load();
        // Stays until somebody has read it
        news.value = text;
    }
}
const end = () => run(async () => { await remove('/search'); ending.value = false; });

function choose(name: string) {
    chosen.value = chosen.value === name ? '' : name;
    [gap.value, spot.value] = [null, null];
    if (field.value) {
        map.value?.show(field.value.ring);
        void show('map');
    }
}
function showGap(item: Gap) {
    [gap.value, chosen.value, spot.value] = [item, '', null];
    map.value?.show(item.rings.flat());
    void show('map');
}
/** "Has anybody looked here?" */
async function ask(place: Point) {
    if (!search.value) return;
    spot.value = { place, answer: null };
    [gap.value, chosen.value] = [null, ''];
    try {
        const answer = await get<Spot>(`/at?latitude=${place[0]}&longitude=${place[1]}`);
        if (spot.value?.place === place) spot.value = { place, answer };
    } catch (error) {
        [spot.value, news.value] = [null, message(error)];
    }
}
/** Drones of others or of another mission */
const toggle = (drone: Drone) => run(() => put(`/drones/${encodeURIComponent(drone.id)}`, { isOut: !drone.isOut }));
</script>

<template>
    <main class="live-page">
        <div v-if="isOver || problem || news || search?.drawing?.failed || search?.drawing?.left || (search?.problem && !isForm)" ref="notices" class="notices">
            <p v-if="isOver" class="note note-stop" role="alert">Keine Verbindung zum Server seit {{ clock(lastAnswer / 1000) }} Uhr. Was seitdem geflogen wurde, fehlt hier.</p>
            <p v-else-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
            <p v-if="search?.problem && !isForm" :class="['note', search.isLoading ? '' : 'note-stop']" :role="search.isLoading ? 'status' : 'alert'">{{ search.problem }}</p>
            <p v-if="search?.drawing?.failed" class="note note-stop" role="alert"><strong>UAV-BOS{{ search.drawing.name ? `, ${search.drawing.name}` : '' }}:</strong> {{ search.drawing.text }}</p>
            <p v-if="search?.drawing?.left" class="note note-stop" role="alert">{{ search.drawing.left }} <button type="button" class="link" @click="run(() => remove('/drawing/left'))">Verstanden</button></p>
            <p v-if="news" class="note note-air" role="status">{{ news }} <button type="button" class="link" @click="news = ''">Verstanden</button></p>
        </div>
        <div class="live-stage">
            <div ref="side" class="live-side">
                <SearchForm v-if="options && isForm" :key="form || 'first'" :options="options" :corners="corners" :corner="corner" :open="form === 'edit' ? opened : null" :offset="offset"
                    @saved="saved" @conflict="conflict" @corners="setCorners" @section="corners = map!.section()">
                    <button v-if="form" type="button" class="btn" @click="cancel">Abbrechen</button>
                </SearchForm>
                <template v-else-if="search">
                    <section class="card pad stack result">
                        <p v-if="isEnded" class="note">Beendet {{ moment(search.endedAt!) }}.</p>
                        <template v-if="area">
                            <div>
                                <h1>{{ percent(area.seen) }} gut gesehen</h1>
                                <div class="seen-bar" aria-hidden="true"><i class="is-seen" :style="{ width: `${(area.seen + area.ticked) * 100}%` }"></i><i class="is-faint" :style="{ width: `${area.faint * 100}%` }"></i><i class="is-rest"></i><i class="is-hidden" :style="{ width: `${area.hidden * 100}%` }"></i></div>
                                <p>von {{ size(area.size) }}<template v-if="search.input.name"> ({{ search.input.name }})</template>. {{ percent(area.faint) }} nur schwach.<template v-if="area.ticked >= 0.005 || ticked">{{ ` Dazu ${percent(area.ticked)} zu Fuß abgesucht${ticked ? `, ${ticked === 1 ? '1 Feld' : `${ticked} Felder`} abgehakt` : ''}.` }}</template></p>
                                <p v-if="area.hidden >= 0.005"><strong>{{ percent(area.hidden) }} unter Bäumen und Gebäuden:</strong> von oben nicht zu beurteilen, dort muss jemand zu Fuß suchen.</p>
                                <p v-if="area.note" :class="/zu viel Grün|keine Höhendaten/.test(area.note) ? 'note note-air' : 'hint'">{{ area.note }}</p>
                            </div>
                            <div v-if="area.gaps.length" class="gaps">
                                <h2>{{ area.gapCount === 1 ? 'Eine Lücke' : `${area.gapCount} Lücken, größte zuerst` }}</h2>
                                <button v-for="(item, i) in area.gaps.slice(0, allGaps ? undefined : GAPS)" :key="i" type="button" class="gap" :aria-pressed="gap === item" @click="showGap(item)"><strong>{{ item.fields.slice(0, 4).join(", ") }}<template v-if="item.fields.length > 4"> und {{ item.fields.length - 4 }} weitere</template></strong><span>{{ size(item.size) }}</span></button>
                                <button v-if="area.gaps.length > GAPS" type="button" class="link" @click="allGaps = !allGaps">{{ allGaps ? 'Weniger zeigen' : 'Alle zeigen' }}</button>
                            </div>
                            <p v-else-if="area.hidden >= 0.05" class="note">Für die Drohnen keine einzelne Lücke über 400 m². {{ percent(area.hidden) }} muss jemand zu Fuß absuchen.</p>
                            <p v-else :class="['note', area.rest < 1000 && !area.note ? 'note-ok' : '']">Keine einzelne Lücke über 400 m².</p>
                            <p v-if="area.rest >= 400" class="hint">{{ area.gaps.length ? 'Dazu' : 'Aber' }} offen in kleinen Stücken: zusammen {{ size(area.rest) }}.</p>
                        </template>
                        <div v-else>
                            <h1>{{ size(search.seenArea) }} gut gesehen</h1>
                            <p>Ohne Suchgebiet kann das Programm keine Lücken zeigen. <button v-if="!isEnded" type="button" class="link" @click="edit('edit')">Suchgebiet eintragen</button></p>
                        </div>
                        <p class="hint">{{ area && area.hidden > 0 && !area.note ? 'Im Schilf, in Gräben und unter neuen Bäumen kann trotz Grün jemand liegen.' : 'Unter Bäumen, im Schilf und in Gebäuden sieht keine Kamera etwas, auch wenn es hier grün ist.' }} Wer sich bewegt, kann in ein abgesuchtes Feld zurücklaufen.</p>
                        <p class="hint">Zählt seit {{ moment(search.input.since) }}, {{ PICTURES[search.input.watching] }}.</p>
                        <details>
                            <summary>So wird gezählt</summary>
                            <ul>
                                <li>Grün: Wer dort im Freien liegt, wäre beim Hinsehen wahrscheinlich aufgefallen. Sicher ist es nie.</li>
                                <li>Es zählen Abstand, Blickwinkel, Zoom und Zeit. Beim besten Blick reichen fünf Sekunden: Wärmebild senkrecht aus 50 m, bei höchstens 5 m/s.</li>
                                <li>Das Tageslichtbild muss näher heran, sonst hebt sich niemand vom Boden ab. Bei Dunkelheit zählt es nur schwach.</li>
                                <li>Orange: noch offen. Gestreift: Es war im Bild, aber zu weit weg, zu flach oder zu kurz.</li>
                                <li v-if="area">Grau: Bäume und Gebäude. Dort sieht keine Kamera etwas, auch nicht, was schräg dahinter liegt.</li>
                                <li>Fehlt ein Wert der Drohne, zählt die Stelle als nicht gesehen.</li>
                                <li>Vergrößert jemand an der M30T das Wärmebild, erfährt es das Programm nicht. Dann ist zu viel grün.</li>
                                <li>Die Blickrichtung der M30T kommt von der Nase der Drohne. Schwenkt ihr die Kamera zur Seite, schaltet den Laser ein.</li>
                            </ul>
                        </details>
                        <div class="actions">
                            <button v-if="!isEnded" type="button" class="btn" @click="edit('edit')">Angaben ändern</button>
                            <template v-else>
                                <button type="button" class="btn btn-primary" @click="edit('new')">Neue Suche</button>
                                <button type="button" class="btn" @click="run(() => post('/search/reopen'))">Wieder öffnen</button>
                            </template>
                            <a class="btn" href="/api/karte.kml" download>Als KML speichern</a>
                        </div>
                    </section>
                    <section v-if="!isEnded" class="card drones">
                        <h2 class="list-head">Drohnen</h2>
                        <div v-for="drone in drones" :key="drone.id" class="drone">
                            <div>
                                <strong>{{ drone.name }}</strong>
                                <p :class="['state', isFlying(drone) && !drone.isOut ? (drone.isGood ? 'state-ok' : 'state-air') : '']">{{ drone.text }}<template v-if="!isFlying(drone) && drone.age !== null && !drone.isOut">, {{ ago(drone.age) }}</template></p>
                            </div>
                            <button type="button" class="link" @click="toggle(drone)">{{ drone.isOut ? 'Mitzählen' : 'Nicht mitzählen' }}</button>
                        </div>
                        <p v-if="!drones.length" class="empty">{{ search.problem ? 'Noch keine Werte von UAV-BOS.' : 'Seit Beginn der Suche ist noch keine Drohne geflogen.' }}</p>
                        <p v-else-if="idle" class="drone hint">{{ idle === 1 ? 'Eine weitere Drohne ist' : `${idle} weitere Drohnen sind` }} seitdem nicht geflogen.</p>
                    </section>
                    <section v-if="area" class="card pad stack">
                        <h2>Felder<template v-if="fieldsLeft">: {{ fieldsLeft }}</template></h2>
                        <div class="fields"><button v-for="item in area.fields" :key="item.name" type="button" :class="['field-key', state(item)]" :aria-pressed="item.name === chosen" @click="choose(item.name)"><strong>{{ item.name }}</strong><span>{{ item.done ? '✓' : isForFeet(item) ? 'zu Fuß' : percent(item.seen) }}</span></button></div>
                    </section>
                    <DrawCard :key="search.id" :search="search" @changed="load" />
                    <div v-if="!isEnded" class="actions">
                        <button v-if="!ending" type="button" class="btn btn-danger" @click="ending = true">Suche beenden</button>
                        <template v-else>
                            <button type="button" class="btn" @click="ending = false">Weitersuchen</button>
                            <button type="button" class="btn btn-danger" @click="end">Für alle beenden</button>
                        </template>
                    </div>
                </template>
                <p v-else class="card pad hint">Wird geladen…</p>
                <p class="hint">Erprobung. Die Karte zeigt, was im Bild war, nicht ob jemand dort ist.</p>
            </div>
            <div ref="mapBox" class="stack map-side" :style="{ scrollMarginTop: `${under + 8}px` }">
                <AreaMap ref="map" :search="search" :corners="corners" :corner="corner" :is-drawing="isForm" :field="chosen" :gap="gap" :spot="spot?.place ?? null" @corners="setCorners" @corner="corner = $event" @tap="ask">
                    <div v-if="spot?.answer && !isForm" class="map-box card pad" role="status">
                        <p><strong>{{ spot.answer.text }}</strong></p>
                        <p v-if="spot.answer.last !== null">{{ spot.answer.passes === 1 ? 'Einmal' : `${spot.answer.passes}-mal` }} hingesehen, zuletzt {{ clock(spot.answer.last) }} Uhr ({{ ago(now - spot.answer.last) }}).</p>
                        <button type="button" class="btn btn-small" @click="spot = null">Schließen</button>
                    </div>
                    <FieldBox v-else-if="field && !isForm" :key="field.name" class="map-box" :search="search!" :field="field" :now="now" :is-ended="isEnded" @changed="load" @close="chosen = ''" @conflict="conflict" :draft="drafts[field.name] ?? ''" @draft="drafts[field.name] = $event" />
                </AreaMap>
                <ul v-if="search && !isForm" class="legend">
                    <li><i class="key-seen"></i>gut gesehen</li><li><i :class="area ? 'key-faint' : 'key-faint-only'"></i>nur schwach</li><li v-if="area"><i class="key-open"></i>noch offen</li><li v-if="area && area.hidden > 0"><i class="key-hidden"></i>Bäume, Gebäude</li><li><i class="key-view"></i>Bild der Kamera jetzt</li>
                </ul>
            </div>
        </div>
    </main>
</template>
