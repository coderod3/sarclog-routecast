import { useEffect, useRef, useState } from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import type { Place, Point, Route, Segment } from './api'
import { levelName, restriction } from './format'

const palette = ['#1d7d4f', '#f0b429', '#e0701d', '#b3243a']
const unknown = '#8891a8'
const ink = '#1b2238'
const xy = (p: Point): L.LatLngTuple => [p.latitude, p.longitude]
const key = import.meta.env.VITE_MAPTILER_KEY
const credit =
  '<a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener noreferrer">© OpenStreetMap contributors</a>'
const brazil: L.LatLngBoundsLiteral = [[-32, -72], [3, -35]]

function pin(point: Point, text: string, title: string, kind = '') {
  return L.marker(xy(point), {
    title,
    icon: L.divIcon({ className: 'pin ' + kind, html: '<b>' + text + '</b>', iconSize: [30, 30], iconAnchor: kind ? [-4, 34] : [15, 15] }),
  })
}

function useMap() {
  const root = useRef<HTMLDivElement>(null)
  const [map, set] = useState<L.Map>()
  const [offline, fail] = useState(false)
  useEffect(() => {
    if (!root.current) return
    const created = L.map(root.current, { zoomSnap: 0.25, zoomControl: false })
    created.attributionControl.setPrefix(false)
    created.fitBounds(brazil)
    L.control.zoom({ position: 'bottomright', zoomInTitle: 'Aproximar', zoomOutTitle: 'Afastar' }).addTo(created)
    // Sem a chave da MapTiler, usa o mapa público do OpenStreetMap.
    L.tileLayer(
      key
        ? 'https://api.maptiler.com/maps/streets-v4/256/{z}/{x}/{y}.png?key=' + encodeURIComponent(key)
        : 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
      {
        maxZoom: 19, updateWhenIdle: true, keepBuffer: 1,
        attribution: (key ? '<a href="https://www.maptiler.com/copyright/">© MapTiler</a> · ' : '') + credit,
      },
    )
      .on('tileerror', () => fail(true))
      .on('tileload', () => fail(false))
      .addTo(created)
    if (key) {
      const logo = new L.Control({ position: 'bottomleft' })
      logo.onAdd = () => {
        const link = L.DomUtil.create('a')
        link.href = 'https://www.maptiler.com'
        link.target = '_blank'
        link.rel = 'noopener noreferrer'
        link.innerHTML = '<img src="https://api.maptiler.com/resources/logo.svg" alt="MapTiler" width="87" height="26">'
        return link
      }
      logo.addTo(created)
    }
    const observer = new ResizeObserver(() => created.invalidateSize({ animate: false }))
    observer.observe(root.current)
    set(created)
    return () => {
      observer.disconnect()
      created.remove()
      set(undefined)
    }
  }, [])
  return { root, map, offline }
}

const Offline = () => <small className="map-note">Mapa de fundo indisponível no momento.</small>

export function PlacesMap({ places }: { places: (Place | null)[] }) {
  const { root, map, offline } = useMap()
  const signature = places.map((p) => (p ? p.latitude + ' ' + p.longitude : '')).join('|')
  useEffect(() => {
    if (!map) return
    const group = L.layerGroup().addTo(map)
    const chosen = places.flatMap((p, i) => (p ? [{ p, i }] : []))
    for (const { p, i } of chosen)
      pin(p, i === 0 ? 'A' : i === places.length - 1 ? 'B' : String(i), p.label).addTo(group)
    if (chosen.length === 1) map.setView(xy(chosen[0].p), 9, { animate: false })
    else if (chosen.length) map.fitBounds(L.latLngBounds(chosen.map(({ p }) => xy(p))), { padding: [90, 90], animate: false })
    return () => {
      group.remove()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [map, signature])
  return (
    <div className="map-wrap">
      <div className="map" ref={root} aria-label="Mapa com os locais escolhidos" />
      {offline && <Offline />}
    </div>
  )
}

export function ConnectionMap({ path, pickup, delivery }: { path: Point[]; pickup: Point; delivery: Point }) {
  const { root, map, offline } = useMap()
  const signature = [path.length, pickup.latitude, pickup.longitude, delivery.latitude, delivery.longitude].join()
  useEffect(() => {
    if (!map) return
    const group = L.layerGroup().addTo(map)
    L.polyline(path.map(xy), { color: '#fff', weight: 9 }).addTo(group)
    const line = L.polyline(path.map(xy), { color: '#2453c6', weight: 5 }).bindTooltip('Rota do caminhão', { sticky: true }).addTo(group)
    pin(pickup, 'C', 'Coleta').bindTooltip('Coleta').addTo(group)
    pin(delivery, 'E', 'Entrega').bindTooltip('Entrega').addTo(group)
    map.fitBounds(line.getBounds().extend(xy(pickup)).extend(xy(delivery)), { padding: [40, 40], animate: false })
    return () => {
      group.remove()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [map, signature])
  return (
    <div className="map-wrap">
      <div className="map" ref={root} aria-label="Mapa da rota do caminhão, com a coleta e a entrega" />
      {offline && <Offline />}
    </div>
  )
}

export function RouteMap({
  routes, selected, segments, via = [], active = -1, choose, pick,
}: {
  routes: Pick<Route, 'geometry' | 'blocked' | 'restrictions' | 'meters'>[]
  selected: number
  segments: Segment[]
  via?: Point[]
  active?: number
  choose?: (route: number) => void
  pick?: (segment: number) => void
}) {
  const { root, map, offline } = useMap()
  const lines = useRef<L.Polyline[]>([])
  const handlers = useRef({ choose, pick })
  useEffect(() => {
    handlers.current = { choose, pick }
  })
  const extent = routes.map((r) => r.geometry.flat().length).join()
  useEffect(() => {
    if (!map) return
    const bounds = L.latLngBounds(routes.flatMap((r) => r.geometry.flat().map(xy)))
    if (bounds.isValid()) map.fitBounds(bounds, { padding: [36, 36], animate: false })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [map, extent])
  useEffect(() => {
    if (!map) return
    const group = L.layerGroup().addTo(map)
    routes.forEach((route, i) => {
      if (i === selected) return
      for (const part of route.geometry) {
        L.polyline(part.map(xy), { color: '#fff', weight: 7, opacity: 0.9 }).addTo(group)
        L.polyline(part.map(xy), { color: '#5f79b5', weight: 4 })
          .bindTooltip('Rota ' + (i + 1) + (route.blocked ? ' (com restrição)' : ''), { sticky: true })
          .on('click', () => handlers.current.choose?.(i))
          .addTo(group)
      }
    })
    for (const part of routes[selected]?.geometry ?? [])
      L.polyline(part.map(xy), { color: ink, weight: 11 }).addTo(group)
    lines.current = segments.map((s, i) =>
      L.polyline(s.points.map(xy), {
        color: palette[s.level ?? -1] ?? unknown, weight: 6, dashArray: s.level == null ? '8 8' : undefined,
      })
        .bindTooltip('Trecho ' + (i + 1) + ': ' + levelName(s.level).toLowerCase(), { sticky: true })
        .on('click', () => handlers.current.pick?.(i))
        .addTo(group),
    )
    for (const r of routes[selected]?.restrictions ?? [])
      pin(r.at, '!', restriction(r, routes[selected].meters), 'limit').addTo(group)
    via.forEach((p, i) => pin(p, String(i + 1), 'Parada ' + (i + 1)).addTo(group))
    const points = routes[selected]?.geometry.flat() ?? []
    if (points.length) {
      pin(points[0], 'A', 'Origem').addTo(group)
      pin(points.at(-1)!, 'B', 'Destino').addTo(group)
    }
    return () => {
      group.remove()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [map, extent, selected, segments])
  useEffect(() => {
    lines.current.forEach((line, i) => {
      line.setStyle({ weight: i === active ? 13 : 6 })
      if (i === active) line.bringToFront()
    })
  }, [active, segments, selected])
  return (
    <div className="map-wrap">
      <div className="map" ref={root} aria-label="Mapa das rotas, com o risco de cada trecho" />
      {offline && <Offline />}
    </div>
  )
}
