<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { get, put, remove, type Mission, type Search } from '../api';
import { message } from '../text';

/** Carries fields and seen areas into a mission of UAV-BOS, only after a click */
const props = defineProps<{ search: Search }>();
const emit = defineEmits<{ changed: [] }>();

const missions = ref<Mission[] | null>(null);
const mission = ref('');
const parts = ref({ fields: props.search.area !== null, seen: true });
const problem = ref('');
const busy = ref(false);
const isStopping = ref(false);
const isOpen = ref(false);
const drawing = computed(() => props.search.drawing);
const canDraw = computed(() => mission.value !== '' && (parts.value.seen || (parts.value.fields && props.search.area !== null)));

/** Whenever a mission can be chosen, also after the end of the last one */
watch(() => isOpen.value && !drawing.value?.mission, async canChoose => {
    if (!canChoose) return;
    [problem.value, missions.value, isStopping.value] = ['', null, false];
    try {
        missions.value = await get<Mission[]>('/missions');
        mission.value = missions.value.length === 1 ? missions.value[0]!.id : '';
    } catch (error) {
        problem.value = message(error);
    }
});
async function run(action: () => Promise<unknown>) {
    busy.value = true;
    problem.value = '';
    try {
        await action();
    } catch (error) {
        problem.value = message(error);
    } finally {
        [busy.value, isStopping.value] = [false, false];
    }
    emit('changed');
}
const draw = () => run(() => put('/drawing', { mission: mission.value, fields: parts.value.fields && props.search.area !== null, seen: parts.value.seen }));
</script>

<template>
    <details class="card change" @toggle="isOpen = ($event.target as HTMLDetailsElement).open">
        <summary>{{ drawing?.mission ? 'Wird nach UAV-BOS übertragen' : 'Nach UAV-BOS übertragen' }}</summary>
        <div class="pad stack">
            <p v-if="drawing?.text && !drawing.failed" class="note" role="status"><strong v-if="drawing.name">{{ drawing.name }}: </strong>{{ drawing.text }}</p>
            <template v-if="drawing?.mission">
                <div v-if="!isStopping"><button type="button" class="btn" :disabled="busy" @click="isStopping = true">Nicht mehr übertragen</button></div>
                <template v-else>
                    <p>Was soll mit dem geschehen, was dort schon steht?</p>
                    <div class="actions">
                        <button type="button" class="btn" :disabled="busy" @click="run(() => remove('/drawing'))">Als Ergebnis stehen lassen</button>
                        <button type="button" class="btn btn-danger" :disabled="busy" @click="run(() => remove('/drawing?remove=true'))">Entfernen</button>
                    </div>
                </template>
            </template>
            <template v-else>
                <p class="hint">Alle in der Mission sehen dann Felder und Gesehenes, auf einer eigenen Ebene „Abgesucht“. Es wird laufend erneuert.</p>
                <p v-if="missions && !missions.length" class="note">Es läuft keine Mission.</p>
                <template v-else-if="missions">
                    <div class="field"><label for="mission">Mission</label><select id="mission" v-model="mission"><option value="" disabled>bitte wählen</option><option v-for="item in missions" :key="item.id" :value="item.id">{{ item.name }}</option></select></div>
                    <label v-if="search.area" class="check"><input v-model="parts.fields" type="checkbox"> Felder mit Stand</label>
                    <label class="check"><input v-model="parts.seen" type="checkbox"> Gesehene Flächen</label>
                    <div><button type="button" class="btn btn-primary" :disabled="busy || !canDraw" @click="draw">Übertragen</button></div>
                </template>
                <p v-else-if="!problem" class="hint">Missionen werden geladen…</p>
            </template>
            <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        </div>
    </details>
</template>
