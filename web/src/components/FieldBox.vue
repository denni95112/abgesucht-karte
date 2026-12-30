<script setup lang="ts">
import { ref, watch } from 'vue';
import { Conflict, put, type Field, type Search } from '../api';
import { ago, clock, message, percent } from '../text';

/** One field: what was seen, and the tick by hand for what a team on foot or a dog has searched */
/** draft: what was typed before the box was closed or another field was opened */
const props = defineProps<{ search: Search; field: Field; now: number; isEnded: boolean; draft: string }>();
const emit = defineEmits<{ changed: []; close: []; conflict: [text: string]; draft: [text: string] }>();

const note = ref(props.draft || props.field.note);
watch(note, text => emit('draft', text));
const problem = ref('');
const busy = ref(false);

async function tick(done: boolean) {
    busy.value = true;
    problem.value = '';
    try {
        await put(`/fields/${encodeURIComponent(props.field.name)}`, { id: props.search.id, version: props.search.version, done, note: done ? note.value : '' });
        emit('draft', '');
        emit('changed');
    } catch (error) {
        if (error instanceof Conflict) emit('conflict', error.message);
        else problem.value = message(error);
    } finally {
        busy.value = false;
    }
}
</script>

<template>
    <section class="card pad stack field-box" :aria-label="`Feld ${field.name}`">
        <div class="field-head"><h2>Feld {{ field.name }}</h2><button type="button" class="btn btn-small" @click="emit('close')">Schließen</button></div>
        <p><strong>{{ percent(field.seen) }} gut gesehen</strong><template v-if="field.faint >= 0.01">, {{ percent(field.faint) }} nur schwach</template><template v-if="field.ticked >= 0.01">, {{ percent(field.ticked) }} zu Fuß abgesucht</template>.
            <template v-if="field.last !== null"> Zuletzt {{ clock(field.last) }} Uhr, {{ ago(now - field.last) }}.</template></p>
        <p v-if="field.hidden >= 0.01">{{ percent(field.hidden) }} liegen unter Bäumen oder Gebäuden. Dort muss jemand zu Fuß suchen.</p>
        <p v-if="field.done" class="note note-ok">Zu Fuß abgesucht{{ field.note ? `: ${field.note}` : '' }}.</p>
        <template v-if="!isEnded">
            <template v-if="!field.done">
                <div class="field"><label for="tick-note">Wer hat hier zu Fuß gesucht?</label><input id="tick-note" v-model="note" type="text" maxlength="200" placeholder="zum Beispiel Trupp 2 oder Hundestaffel"></div>
                <div><button type="button" class="btn btn-primary" :disabled="busy" @click="tick(true)">Feld {{ field.name }} abhaken</button></div>
            </template>
            <div v-else><button type="button" class="btn" :disabled="busy" @click="tick(false)">Haken wieder entfernen</button></div>
        </template>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
    </section>
</template>
