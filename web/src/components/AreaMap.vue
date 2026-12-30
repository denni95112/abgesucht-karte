<script setup lang="ts">
import L from 'leaflet';
import { onBeforeUnmount, onMounted, useTemplateRef, watch } from 'vue';
import type { Gap, Point, Search } from '../api';
import { percent } from '../text';

/** isDrawing: a tap on the map is a corner of the search area */
const props = defineProps<{ search: Search | null; corners: Point[]; corner: number; isDrawing: boolean; field: string; gap: Gap | null; spot: Point | null }>();
const emit = defineEmits<{ corners: [corners: Point[]]; corner: [i: number]; tap: [place: Point] }>();

const box = useTemplateRef<HTMLElement>('box');
const icon = (className: string, text = '') => L.divIcon({ className: '', html: `<div class="${className}">${text}</div>`, iconSize: [0, 0] });
let map: L.Map | null = null;
let observer: ResizeObserver | null = null;
/** Usually one. While a newer one is loading the old one stays, otherwise the map would flicker */
let pictures: { search: number; version: string; layer: L.ImageOverlay; isLoaded: boolean }[] = [];
let shownFor = '';
let tapTimer = 0;
const fields = L.layerGroup();
const views = L.layerGroup();
const marks = L.layerGroup();
const drones = L.layerGroup();
const cornerMarks = L.layerGroup();
const still = { interactive: false, smoothFactor: 0.5 };

function dropPictures(drop: (picture: (typeof pictures)[number], i: number) => boolean) {
    pictures = pictures.filter((picture, i) => {
        if (drop(picture, i)) picture.layer.remove();
        return !drop(picture, i);
    });
}
function drawPicture() {
    const search = props.isDrawing ? null : props.search;
    const now = search?.picture ?? null;
    // Never what was seen in another search
    dropPictures(picture => !now || picture.search !== search!.id);
    if (!map || !now || pictures.at(-1)?.version === now.version) return;
    const [south, west, north, east] = now.bounds;
    const layer = L.imageOverlay(`/api/picture?v=${encodeURIComponent(now.version)}`, [[south, west], [north, east]], { className: 'seen-picture', interactive: false });
    const next = { search: search!.id, version: now.version, layer, isLoaded: false };
    pictures.push(next);
    layer.on('load', () => {
        next.isLoaded = true;
        const at = pictures.indexOf(next);
        dropPictures((_, i) => i < at);
    });
    // It comes back with the next update, until then the one before it stays
    layer.on('error', () => dropPictures(picture => picture === next));
    layer.addTo(map);
}

/** Names only where they fit into their field */
function drawFields() {
    fields.clearLayers();
    if (!map || props.isDrawing) return;
    const area = props.search?.area;
    for (const field of area?.fields ?? []) {
        L.polygon(field.ring, { className: `field-edge${field.name === props.field ? ' chosen' : ''}`, fill: false, ...still }).addTo(fields);
        const [a, , c] = field.ring.map(point => map!.latLngToContainerPoint(point));
        const width = Math.max(Math.abs(a!.x - c!.x), Math.abs(a!.y - c!.y));
        if (width < 46) continue;
        const middle = L.latLngBounds(field.ring).getCenter();
        const text = field.done ? '✓' : width < 74 ? '' : field.full && field.hidden >= 0.05 ? 'zu Fuß' : percent(field.seen);
        L.marker(middle, { icon: icon('field-name', `<b>${field.name}</b>${text ? `<span>${text}</span>` : ''}`), interactive: false, keyboard: false }).addTo(fields);
    }
    if (area) L.polygon(area.ring, { className: 'area-edge', fill: false, ...still }).addTo(fields);
    if (props.gap) L.polygon(props.gap.rings, { className: 'gap-edge', fill: false, ...still }).addTo(fields);
}

function drawDrones() {
    drones.clearLayers();
    views.clearLayers();
    if (props.isDrawing) return;
    for (const drone of props.search?.drones ?? []) {
        if (!drone.place || (drone.age ?? 1e9) > 600) continue;
        for (const view of drone.views) L.polygon(view, { className: `view-edge${drone.isGood ? '' : ' weak'}`, ...still }).addTo(views);
        const isOld = (drone.age ?? 0) > 30;
        const turn = drone.heading === null ? '' : `<i style="transform:rotate(${Math.round(drone.heading)}deg)"></i>`;
        const mark = L.marker(drone.place, { icon: icon(`map-drone${isOld ? ' old' : ''}`, turn), interactive: false, keyboard: false, zIndexOffset: 500 }).addTo(drones);
        // As text, a name can hold anything
        const name = document.createElement('span');
        name.textContent = drone.name;
        mark.bindTooltip(name, { permanent: true, direction: 'right', offset: [12, 0], className: 'map-name' });
    }
}

function drawSpot() {
    marks.clearLayers();
    if (props.spot && !props.isDrawing) L.marker(props.spot, { icon: icon('map-spot'), interactive: false, keyboard: false, zIndexOffset: 400 }).addTo(marks);
}

function drawCorners() {
    cornerMarks.clearLayers();
    if (!props.isDrawing) return;
    const ring = L.polygon(props.corners, { className: 'draw-edge', ...still }).addTo(cornerMarks);
    props.corners.forEach((corner, i) => {
        const mark = L.marker(corner, { icon: icon(`map-corner${i === props.corner ? ' chosen' : ''}`, String(i + 1)), draggable: true, autoPan: true, alt: `Ecke ${i + 1}`, zIndexOffset: 600 }).addTo(cornerMarks);
        mark.on('click', () => emit('corner', i));
        mark.on('drag', () => {
            const { lat, lng } = mark.getLatLng();
            ring.setLatLngs(props.corners.map((point, k) => (k === i ? [lat, lng] : point)));
        });
        mark.on('dragend', () => {
            const { lat, lng } = mark.getLatLng();
            emit('corners', props.corners.map((point, k) => (k === i ? round(lat, lng) : point)));
            emit('corner', i);
        });
    });
}

const round = (latitude: number, longitude: number): Point => [Number(latitude.toFixed(6)), Number(longitude.toFixed(6))];

/** The search area, or what was seen, or the drones */
function showAll() {
    if (!map) return;
    const { search } = props;
    const points: L.LatLngTuple[] = props.isDrawing ? [...props.corners] : [...(search?.area?.ring ?? [])];
    if (!points.length && !props.isDrawing && search?.picture) points.push([search.picture.bounds[0], search.picture.bounds[1]], [search.picture.bounds[2], search.picture.bounds[3]]);
    if (!points.length) for (const drone of search?.drones ?? []) if (drone.place) points.push(drone.place);
    if (points.length) map.fitBounds(L.latLngBounds(points), { padding: [30, 30], maxZoom: 18, animate: false });
}
function show(points: Point[]) {
    if (points.length) map?.fitBounds(L.latLngBounds(points), { padding: [70, 70], maxZoom: 17 });
}
/** A rectangle a little smaller than what the map shows */
function section(): Point[] {
    const view = map!.getBounds().pad(-0.12);
    return [round(view.getNorth(), view.getWest()), round(view.getNorth(), view.getEast()), round(view.getSouth(), view.getEast()), round(view.getSouth(), view.getWest())];
}
defineExpose({ showAll, show, section });

/** On a side: between its two corners. Anywhere else: after the last one */
function addCorner(at: L.LatLng, place: Point) {
    const near = 22; // pixels, a finger
    const point = map!.latLngToContainerPoint(at);
    const spots = props.corners.map(corner => map!.latLngToContainerPoint(corner));
    let [best, after] = [near, spots.length - 1];
    if (spots.length > 2) spots.forEach((a, i) => {
        const away = L.LineUtil.pointToSegmentDistance(point, a, spots[(i + 1) % spots.length]!);
        if (away < best) [best, after] = [away, i];
    });
    emit('corners', [...props.corners.slice(0, after + 1), place, ...props.corners.slice(after + 1)]);
    emit('corner', after + 1);
}

function tap(event: L.LeafletMouseEvent) {
    // A double tap only zooms
    clearTimeout(tapTimer);
    tapTimer = window.setTimeout(() => {
        const place = round(event.latlng.lat, event.latlng.lng);
        if (props.isDrawing) addCorner(event.latlng, place);
        else emit('tap', place);
    }, 260);
}

/** A new search or another area is shown as a whole, an update leaves the section as it is */
function follow() {
    const { search } = props;
    const key = search ? JSON.stringify([search.id, search.input.area, search.input.area ? '' : Boolean(search.picture)]) : '';
    if (key === shownFor || props.isDrawing) return;
    shownFor = key;
    if (search) showAll();
}

onMounted(() => {
    map = L.map(box.value!).setView([53.38, 7.35], 10);
    map.attributionControl.setPrefix(false);
    L.control.scale({ imperial: false }).addTo(map);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 20, maxNativeZoom: 19, attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>' }).addTo(map);
    for (const layer of [fields, views, marks, drones, cornerMarks]) layer.addTo(map);
    map.on('click', tap);
    map.on('dblclick', () => clearTimeout(tapTimer));
    map.on('zoomend', drawFields);
    observer = new ResizeObserver(() => map?.invalidateSize({ animate: false }));
    observer.observe(box.value!);
    follow();
    for (const draw of [drawPicture, drawFields, drawDrones, drawSpot, drawCorners]) draw();
});
onBeforeUnmount(() => {
    observer?.disconnect();
    clearTimeout(tapTimer);
    map?.remove();
    map = null;
});
watch(() => props.search, () => { follow(); drawPicture(); drawFields(); drawDrones(); });
watch(() => [props.field, props.gap], drawFields);
watch(() => props.spot, drawSpot);
watch(() => [props.corners, props.corner], drawCorners);
watch(() => props.isDrawing, () => { for (const draw of [drawPicture, drawFields, drawDrones, drawSpot, drawCorners]) draw(); follow(); });
</script>

<template>
    <div :class="['map-frame', { choosing: isDrawing }]">
        <div ref="box" class="map" role="region" aria-label="Karte"></div>
        <button v-if="search || corners.length" type="button" class="btn btn-small map-fit" @click="showAll">Alles zeigen</button>
        <slot />
    </div>
</template>
