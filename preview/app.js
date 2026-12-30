import { mountDetail } from './detail.js';
import { openDialog } from './desktop.js';
import { coverageSummary, mountCoverage } from './coverage.js';
import { getActiveAccountLabel, openProfiles } from './profiles.js';
import { createInitialRuns, SAMPLE_PROMPT } from './scenarios.js';
import {
  statusKey,
  hasArtifact,
  buildCaseGroups,
  isGroupExpanded,
  setGroupExpanded,
  setAllGroupsExpanded,
  partitionEvidenceClusters
} from './groups.js';

/* ==========================================================================
   Inline Monochrome SVG Icon Helper (Lucide kebab-case, zero external deps)
   ========================================================================== */

const ICONS = {
  casesnap: '<path d="M4 8V6a2 2 0 0 1 2-2h2"/><path d="M20 8V6a2 2 0 0 0-2-2h-2"/><path d="M4 16v2a2 2 0 0 0 2 2h2"/><path d="M20 16v2a2 2 0 0 1-2 2h-2"/><circle cx="12" cy="12" r="2.2" fill="currentColor" stroke="none"/>',
  'panel-left': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/>',
  'panel-left-close': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="m16 15-3-3 3-3"/>',
  'panel-left-open': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="m14 9 3 3-3 3"/>',
  sidebar: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/>',
  menu: '<path d="M4 6h16"/><path d="M4 12h16"/><path d="M4 18h16"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  plus: '<path d="M12 5v14"/><path d="M5 12h14"/>',
  minus: '<path d="M5 12h14"/>',
  x: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
  close: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
  check: '<path d="M20 6 9 17l-5-5"/>',
  'check-circle': '<circle cx="12" cy="12" r="9"/><path d="m9 12 2 2 4-4"/>',
  'check-circle-2': '<circle cx="12" cy="12" r="9"/><path d="m9 12 2 2 4-4"/>',
  'circle-check': '<circle cx="12" cy="12" r="9"/><path d="m9 12 2 2 4-4"/>',
  'x-circle': '<circle cx="12" cy="12" r="9"/><path d="m15 9-6 6"/><path d="m9 9 6 6"/>',
  'circle-x': '<circle cx="12" cy="12" r="9"/><path d="m15 9-6 6"/><path d="m9 9 6 6"/>',
  'alert-circle': '<circle cx="12" cy="12" r="9"/><path d="M12 8v4"/><path d="M12 16h.01"/>',
  'circle-alert': '<circle cx="12" cy="12" r="9"/><path d="M12 8v4"/><path d="M12 16h.01"/>',
  'alert-triangle': '<path d="m10.3 3.9-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.7-3.1l-8-14a2 2 0 0 0-3.4 0Z"/><path d="M12 9v4"/><path d="M12 17h.01"/>',
  'triangle-alert': '<path d="m10.3 3.9-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.7-3.1l-8-14a2 2 0 0 0-3.4 0Z"/><path d="M12 9v4"/><path d="M12 17h.01"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4"/><path d="M12 8h.01"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  loader: '<path d="M12 2v4"/><path d="M12 18v4"/><path d="m4.93 4.93 2.83 2.83"/><path d="m16.24 16.24 2.83 2.83"/><path d="M2 12h4"/><path d="M18 12h4"/><path d="m4.93 19.07 2.83-2.83"/><path d="m16.24 7.76 2.83-2.83"/>',
  'loader-2': '<path d="M21 12a9 9 0 1 1-6.22-8.56"/>',
  circle: '<circle cx="12" cy="12" r="9"/>',
  'circle-dot': '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="2.2" fill="currentColor" stroke="none"/>',
  'circle-dashed': '<path d="M10.1 2.18a9.93 9.93 0 0 1 3.8 0"/><path d="M17.6 3.71a9.95 9.95 0 0 1 2.69 2.7"/><path d="M21.82 10.1a9.93 9.93 0 0 1 0 3.8"/><path d="M20.29 17.6a9.95 9.95 0 0 1-2.7 2.69"/><path d="M13.9 21.82a9.94 9.94 0 0 1-3.8 0"/><path d="M6.4 20.29a9.95 9.95 0 0 1-2.69-2.7"/><path d="M2.18 13.9a9.93 9.93 0 0 1 0-3.8"/><path d="M3.71 6.4a9.95 9.95 0 0 1 2.7-2.69"/>',
  ban: '<circle cx="12" cy="12" r="9"/><path d="m5.6 5.6 12.8 12.8"/>',
  'chevron-down': '<path d="m6 9 6 6 6-6"/>',
  'chevron-up': '<path d="m18 15-6-6-6 6"/>',
  'chevron-right': '<path d="m9 18 6-6-6-6"/>',
  'chevron-left': '<path d="m15 18-6-6 6-6"/>',
  'chevrons-up-down': '<path d="m7 15 5 5 5-5"/><path d="m7 9 5-5 5 5"/>',
  'chevrons-down-up': '<path d="m7 20 5-5 5 5"/><path d="m7 4 5 5 5-5"/>',
  'arrow-left': '<path d="m12 19-7-7 7-7"/><path d="M19 12H5"/>',
  'arrow-right': '<path d="M5 12h14"/><path d="m12 5 7 7-7 7"/>',
  'arrow-up-right': '<path d="M7 17 17 7"/><path d="M7 7h10v10"/>',
  'more-horizontal': '<circle cx="6" cy="12" r="1.2" fill="currentColor" stroke="none"/><circle cx="12" cy="12" r="1.2" fill="currentColor" stroke="none"/><circle cx="18" cy="12" r="1.2" fill="currentColor" stroke="none"/>',
  'more-vertical': '<circle cx="12" cy="6" r="1.2" fill="currentColor" stroke="none"/><circle cx="12" cy="12" r="1.2" fill="currentColor" stroke="none"/><circle cx="12" cy="18" r="1.2" fill="currentColor" stroke="none"/>',
  workflow: '<rect width="7" height="7" x="3" y="3" rx="1.5"/><path d="M7 10v4a2 2 0 0 0 2 2h5"/><rect width="7" height="7" x="14" y="13" rx="1.5"/>',
  'git-branch': '<path d="M6 3v12"/><circle cx="18" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><path d="M18 9a9 9 0 0 1-9 9"/>',
  'git-compare': '<circle cx="18" cy="18" r="3"/><circle cx="6" cy="6" r="3"/><path d="M13 6h3a2 2 0 0 1 2 2v7"/><path d="M11 18H8a2 2 0 0 1-2-2V9"/>',
  'panel-bottom': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M3 15h18"/>',
  wifi: '<path d="M5 12.55a11 11 0 0 1 14.08 0"/><path d="M8.53 16.11a6 6 0 0 1 6.95 0"/><path d="M12 20h.01"/>',
  'volume-2': '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/>',
  layers: '<path d="m12 3 9 4.5-9 4.5-9-4.5Z"/><path d="m3 12 9 4.5 9-4.5"/><path d="m3 16.5 9 4.5 9-4.5"/>',
  activity: '<path d="M22 12h-4l-3 8-6-16-3 8H2"/>',
  'list-checks': '<path d="m3 7 2 2 4-4"/><path d="m3 17 2 2 4-4"/><path d="M13 6h8"/><path d="M13 12h8"/><path d="M13 18h8"/>',
  image: '<rect width="18" height="18" x="3" y="3" rx="2"/><circle cx="9" cy="9" r="1.8"/><path d="m21 15-4.5-4.5a1.5 1.5 0 0 0-2.1 0L6 19"/>',
  images: '<rect width="16" height="16" x="5" y="3" rx="2"/><circle cx="10" cy="8.5" r="1.5"/><path d="m21 13-3.8-3.8a1.4 1.4 0 0 0-2 0L9 15.5"/><path d="M5 7H4a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-1"/>',
  camera: '<path d="M14.5 4h-5L7 7H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2h-3l-2.5-3Z"/><circle cx="12" cy="13" r="3"/>',
  video: '<path d="m16 13 5.2 3.1A1 1 0 0 0 22 15.2V8.8a1 1 0 0 0-1.5-.9L16 11"/><rect width="14" height="12" x="2" y="6" rx="2"/>',
  film: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M7 3v18"/><path d="M17 3v18"/><path d="M3 12h18"/><path d="M3 7.5h4"/><path d="M3 16.5h4"/><path d="M17 7.5h4"/><path d="M17 16.5h4"/>',
  play: '<polygon points="6 4 20 12 6 20 6 4"/>',
  square: '<rect width="14" height="14" x="5" y="5" rx="2"/>',
  pause: '<rect width="4" height="14" x="6" y="5" rx="1"/><rect width="4" height="14" x="14" y="5" rx="1"/>',
  'rotate-ccw': '<path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5"/>',
  'refresh-cw': '<path d="M21 12a9 9 0 0 0-15.4-6.4L3 8"/><path d="M3 3v5h5"/><path d="M3 12a9 9 0 0 0 15.4 6.4L21 16"/><path d="M16 16h5v5"/>',
  repeat: '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
  'step-forward': '<polygon points="6 4 16 12 6 20 6 4"/><path d="M18 5v14"/>',
  globe: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18"/><path d="M12 3a14 14 0 0 1 0 18"/><path d="M12 3a14 14 0 0 0 0 18"/>',
  'app-window': '<rect width="20" height="16" x="2" y="4" rx="2"/><path d="M2 9h20"/><path d="M6 6.5h.01"/><path d="M9 6.5h.01"/>',
  browser: '<rect width="20" height="16" x="2" y="4" rx="2"/><path d="M2 9h20"/><path d="M6 6.5h.01"/><path d="M9 6.5h.01"/>',
  monitor: '<rect width="20" height="14" x="2" y="3" rx="2"/><path d="M8 21h8"/><path d="M12 17v4"/>',
  laptop: '<path d="M4 5a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v11H4V5Z"/><path d="M2 19h20"/>',
  terminal: '<path d="m4 17 6-5-6-5"/><path d="M12 19h8"/>',
  code: '<path d="m16 18 6-6-6-6"/><path d="m8 6-6 6 6 6"/>',
  'code-2': '<path d="m18 16 4-4-4-4"/><path d="m6 8-4 4 4 4"/><path d="m14.5 4-5 16"/>',
  'flask-conical': '<path d="M10 2v7.3L4.7 18.5A2 2 0 0 0 6.4 21.5h11.2a2 2 0 0 0 1.7-3L14 9.3V2"/><path d="M8.5 2h7"/><path d="M7 16h10"/>',
  'file-text': '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Z"/><path d="M14 2v6h6"/><path d="M8 13h8"/><path d="M8 17h6"/>',
  'file-code': '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Z"/><path d="M14 2v6h6"/><path d="m10 13-2 2 2 2"/><path d="m14 13 2 2-2 2"/>',
  folder: '<path d="M4 20h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9l-2-2.6A2 2 0 0 0 8.5 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1Z"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/>',
  moon: '<path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5Z"/>',
  download: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m7 10 5 5 5-5"/><path d="M12 15V3"/>',
  upload: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m17 8-5-5-5 5"/><path d="M12 3v12"/>',
  package: '<path d="m16.5 9.4-9-5.19"/><path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"/><path d="M3.27 6.96 12 12.01l8.73-5.05"/><path d="M12 22.08V12"/>',
  copy: '<rect width="13" height="13" x="9" y="9" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
  clipboard: '<rect width="8" height="4" x="8" y="2" rx="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/>',
  'clipboard-check': '<rect width="8" height="4" x="8" y="2" rx="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><path d="m9 14 2 2 4-4"/>',
  trash: '<path d="M3 6h18"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"/><path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
  'trash-2': '<path d="M3 6h18"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"/><path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/><path d="M10 11v6"/><path d="M14 11v6"/>',
  eye: '<path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7-10-7-10-7Z"/><circle cx="12" cy="12" r="3"/>',
  'eye-off': '<path d="M9.9 4.2A10.9 10.9 0 0 1 12 4c6.5 0 10 8 10 8a18.5 18.5 0 0 1-2.2 3.2"/><path d="M6.6 6.6A13.5 13.5 0 0 0 2 12s3.5 8 10 8a9.7 9.7 0 0 0 5.4-1.6"/><path d="m2 2 20 20"/>',
  maximize: '<path d="M8 3H5a2 2 0 0 0-2 2v3"/><path d="M21 8V5a2 2 0 0 0-2-2h-3"/><path d="M3 16v3a2 2 0 0 0 2 2h3"/><path d="M16 21h3a2 2 0 0 0 2-2v-3"/>',
  'maximize-2': '<path d="M15 3h6v6"/><path d="M9 21H3v-6"/><path d="M21 3l-7 7"/><path d="M3 21l7-7"/>',
  'zoom-in': '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/><path d="M11 8v6"/><path d="M8 11h6"/>',
  'zoom-out': '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/><path d="M8 11h6"/>',
  'external-link': '<path d="M15 3h6v6"/><path d="M10 14 21 3"/><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/>',
  link: '<path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/>',
  shield: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10Z"/>',
  'shield-alert': '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10Z"/><path d="M12 8v4"/><path d="M12 16h.01"/>',
  'shield-check': '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10Z"/><path d="m9 12 2 2 4-4"/>',
  lock: '<rect width="16" height="11" x="4" y="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
  server: '<rect width="20" height="8" x="2" y="2" rx="2"/><rect width="20" height="8" x="2" y="14" rx="2"/><path d="M6 6h.01"/><path d="M6 18h.01"/>',
  cpu: '<rect width="14" height="14" x="5" y="5" rx="2"/><rect width="6" height="6" x="9" y="9" rx="1"/><path d="M9 2v3"/><path d="M15 2v3"/><path d="M9 19v3"/><path d="M15 19v3"/><path d="M2 9h3"/><path d="M2 15h3"/><path d="M19 9h3"/><path d="M19 15h3"/>',
  bug: '<path d="m8 2 1.88 1.88"/><path d="M14.12 3.88 16 2"/><path d="M9 7.13v-1a3 3 0 1 1 6 0v1"/><path d="M12 20c-3.3 0-6-2.7-6-6v-3a4 4 0 0 1 4-4h4a4 4 0 0 1 4 4v3c0 3.3-2.7 6-6 6Z"/><path d="M12 20v-9"/><path d="M6 13H2"/><path d="M22 13h-4"/>',
  bot: '<rect width="16" height="12" x="4" y="8" rx="2"/><path d="M12 8V4H8"/><path d="M2 14h2"/><path d="M20 14h2"/><path d="M9 13v2"/><path d="M15 13v2"/>',
  history: '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l3 2"/>',
  filter: '<polygon points="22 3 2 3 10 12.46 10 19 14 21 14 12.46 22 3"/>',
  'sliders-horizontal': '<path d="M21 4h-7"/><path d="M10 4H3"/><path d="M21 12h-9"/><path d="M8 12H3"/><path d="M21 20h-5"/><path d="M12 20H3"/><path d="M14 2v4"/><path d="M8 10v4"/><path d="M16 18v4"/>',
  power: '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
  sparkles: '<path d="m12 3-1.9 5.8a2 2 0 0 1-1.3 1.3L3 12l5.8 1.9a2 2 0 0 1 1.3 1.3L12 21l1.9-5.8a2 2 0 0 1 1.3-1.3L21 12l-5.8-1.9a2 2 0 0 1-1.3-1.3Z"/>',
  'hard-drive': '<path d="M22 12H2"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11Z"/><path d="M6 16h.01"/><path d="M10 16h.01"/>',
  'wifi-off': '<path d="M2 2 22 22"/><path d="M8.5 16.5a5 5 0 0 1 7 0"/><path d="M5 12.859a10 10 0 0 1 5.17-2.69"/><path d="M19 12.859a10 10 0 0 0-2.007-1.523"/><path d="M12 20h.01"/>',
  'help-circle': '<circle cx="12" cy="12" r="9"/><path d="M9.1 9a3 3 0 0 1 5.8 1c0 2-3 3-3 3"/><path d="M12 17h.01"/>',
  user: '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
  users: '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/>',
  'user-check': '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><polyline points="16 11 18 13 22 9"/>',
  'user-plus': '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" x2="19" y1="8" y2="14"/><line x1="22" x2="16" y1="11" y2="11"/>',
  key: '<circle cx="7.5" cy="15.5" r="5.5"/><path d="m21 2-9.6 9.6"/><path d="m15.5 7.5 3 3L22 7l-3-3"/>',
  'key-round': '<path d="M2.586 17.414A2 2 0 0 0 2 18.828V21a1 1 0 0 0 1 1h3a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h1a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h.172a2 2 0 0 0 1.414-.586l.814-.814a6.5 6.5 0 1 0-4-4z"/><circle cx="16.5" cy="7.5" r=".5" fill="currentColor"/>',
  'log-in': '<path d="M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4"/><polyline points="10 17 15 12 10 7"/><line x1="15" x2="3" y1="12" y2="12"/>',
  'log-out': '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/>',
  save: '<path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z"/><polyline points="17 21 17 13 7 13 7 21"/><polyline points="7 3 7 8 15 8"/>',
  pencil: '<path d="M17 3a2.85 2.83 0 1 1 4 4L7.5 20.5 2 22l1.5-5.5Z"/>',
  'pie-chart': '<path d="M21.21 15.89A10 10 0 1 1 8 2.83"/><path d="M22 12A10 10 0 0 0 12 2v10z"/>',
  'file-check': '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Z"/><path d="M14 2v6h6"/><path d="m9 15 2 2 4-4"/>'
};

export function icon(name, size = 16) {
  const safeName = String(name || 'circle').toLowerCase();
  const s = Number.isFinite(Number(size)) ? Number(size) : 16;
  const body = ICONS[safeName] || ICONS.circle;
  return `<svg class="cs-icon" data-icon="${esc(safeName)}" width="${s}" height="${s}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
}

window.icon = icon;

/* ==========================================================================
   Utilities
   ========================================================================== */

function esc(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function statusIconHtml(status, size = 14) {
  const k = statusKey(status);
  if (k === 'passed') return `<span class="ink-green btn-ico" title="Passed">${icon('check-circle-2', size)}</span>`;
  if (k === 'failed') return `<span class="ink-red btn-ico" title="Failed">${icon('x-circle', size)}</span>`;
  if (k === 'running') return `<span class="ink-blue btn-ico is-spinning" title="Running">${icon('loader-2', size)}</span>`;
  if (k === 'blocked') return `<span class="ink-amber btn-ico" title="Blocked">${icon('alert-triangle', size)}</span>`;
  if (k === 'waiting') return `<span class="ink-muted btn-ico" title="Waiting">${icon('clock', size)}</span>`;
  return `<span class="ink-muted btn-ico" title="Pending">${icon('circle-dashed', size)}</span>`;
}

function canReproduce(item) {
  if (!item || item.type !== 'Browser') return false;
  const k = statusKey(item.status);
  return k === 'failed' || k === 'blocked';
}

function isRunComplete(run) {
  const k = statusKey(run?.status);
  return k !== 'running' && k !== 'waiting';
}

function runScopeKey(run) {
  return run ? `${run.ticket}:${run.id}` : '';
}

async function copyToClipboard(text) {
  if (navigator.clipboard && navigator.clipboard.writeText) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch (_) {}
  }
  const ta = document.createElement('textarea');
  ta.value = text;
  ta.style.position = 'fixed';
  ta.style.opacity = '0';
  document.body.appendChild(ta);
  ta.select();
  try {
    document.execCommand('copy');
  } catch (_) {}
  ta.remove();
  return true;
}

/* ==========================================================================
   Application State
   ========================================================================== */

const state = {
  runs: createInitialRuns(),
  project: 'my-app',
  activeTicket: 'AUTH-123',
  activeRevision: 'R042',
  tab: 'pipeline', // 'pipeline' | 'evidence'
  filter: 'all', // 'all' | 'failed' | 'passed' | 'running' | 'blocked'
  caseQuery: '',
  evidenceFilterByRun: new Map(), // `${ticket}:${id}` -> 'issues' | 'media' | 'all'
  evidenceSelectedCase: new Map(), // `${ticket}:${id}` -> caseId
  evidenceClosedByUser: new Set(), // `${ticket}:${id}`
  groupExpansion: new Map(), // `${ticket}:${id}:${view}` -> Map(groupKey -> bool)
  clusterExpansion: new Map(), // `${ticket}:${id}:${clusterKey}` -> bool
  sidebarCollapsed: false,
  drawerOpen: false,
  selectedStageId: null,
  selectedCaseId: null,
  detailOpen: false,
  detailMode: null, // 'case' | 'coverage' | null
  detailCleanup: null,
  checkedCases: new Set(),
  pendingDeleteIds: null,
  theme: 'light', // 'light' | 'dark' | 'system'
  suppressHash: false
};

const els = {};
const $ = (id) => document.getElementById(id);

const systemDarkMedia = window.matchMedia
  ? window.matchMedia('(prefers-color-scheme: dark)')
  : null;

function applyTheme(value) {
  const mode = value === 'dark' || value === 'light' || value === 'system' ? value : 'light';
  state.theme = mode;
  const resolved = mode === 'system'
    ? (systemDarkMedia && systemDarkMedia.matches ? 'dark' : 'light')
    : mode;
  document.documentElement.setAttribute('data-theme', resolved);
}

if (systemDarkMedia && systemDarkMedia.addEventListener) {
  systemDarkMedia.addEventListener('change', () => {
    if (state.theme === 'system') applyTheme('system');
  });
}

/* ==========================================================================
   Toast, Run Helpers & Context Factory (Exact Shared Contract)
   ========================================================================== */

function showToast(text) {
  if (!text || !els.toastHost) return;
  const node = document.createElement('div');
  node.className = 'toast';
  node.textContent = String(text);
  els.toastHost.appendChild(node);
  window.setTimeout(() => {
    node.remove();
  }, 3200);
}

function getLiveApi() {
  return window.caseSnapLive || null;
}

function getRuns() {
  const live = getLiveApi();
  if (live && Array.isArray(live.runs)) return live.runs;
  return state.runs;
}

function runRecencyRank(run) {
  const ts = run?.updatedAt ?? run?.startedAt ?? run?.createdAt ?? run?.timestamp;
  if (ts !== undefined && ts !== null) {
    const num = typeof ts === 'number' ? ts : Date.parse(String(ts));
    if (Number.isFinite(num)) return { kind: 2, value: num };
  }
  const m = String(run?.id || '').match(/(\d+)/);
  if (m) return { kind: 1, value: Number(m[1]) };
  return { kind: 0, value: 0 };
}

function isNewerRun(candidate, existing) {
  const a = runRecencyRank(candidate);
  const b = runRecencyRank(existing);
  if (a.kind === b.kind && a.kind > 0) return a.value > b.value;
  if (a.kind !== b.kind) return a.kind > b.kind;
  return false;
}

function dedupeLatestByTicket(runs) {
  const byTicket = new Map();
  const order = [];
  for (const r of runs || []) {
    if (!r || !r.ticket) continue;
    const key = String(r.ticket).toUpperCase();
    if (!byTicket.has(key)) {
      byTicket.set(key, r);
      order.push(key);
    } else if (isNewerRun(r, byTicket.get(key))) {
      byTicket.set(key, r);
    }
  }
  return order.map((key) => byTicket.get(key));
}

function resolveAccountLabel(run) {
  if (!run) return 'No account';
  const live = getLiveApi();
  if (live && typeof live.accountLabel === 'function') {
    return String(live.accountLabel(run) || '').trim() || 'No account';
  }
  return getActiveAccountLabel(run.project, run.url) || 'No account';
}

function getActiveRun() {
  if (!state.project) return null;
  const base = dedupeLatestByTicket(getRuns()).find((r) => r.ticket === state.activeTicket) || null;
  if (!base) return null;
  return (base.snapshots && base.snapshots[state.activeRevision]) || base;
}

function computeRunCounts(run) {
  const counts = {
    total: run.cases.length,
    completed: 0,
    passed: 0,
    failed: 0,
    running: 0,
    blocked: 0,
    pending: 0,
    media: 0
  };
  for (const c of run.cases) {
    const k = statusKey(c.status);
    if (k === 'passed') {
      counts.passed += 1;
      counts.completed += 1;
    } else if (k === 'failed') {
      counts.failed += 1;
      counts.completed += 1;
    } else if (k === 'blocked') {
      counts.blocked += 1;
      counts.completed += 1;
    } else if (k === 'running') {
      counts.running += 1;
    } else {
      counts.pending += 1;
    }
    if (hasArtifact(c)) {
      counts.media += 1;
    }
  }
  return counts;
}

function getEvidenceFilter(run) {
  const scope = runScopeKey(run);
  const counts = computeRunCounts(run);
  const issuesCount = counts.failed + counts.blocked;
  const fallback = issuesCount > 0 ? 'issues' : counts.media > 0 ? 'media' : 'all';
  if (state.evidenceFilterByRun.has(scope)) {
    const saved = state.evidenceFilterByRun.get(scope);
    if ((saved === 'issues' && issuesCount === 0) || (saved === 'media' && counts.media === 0)) {
      state.evidenceFilterByRun.set(scope, fallback);
      return fallback;
    }
    return saved;
  }
  return fallback;
}

function setEvidenceFilter(run, value) {
  state.evidenceFilterByRun.set(runScopeKey(run), value);
}

function buildSelectedExportHtml(run, cases, isSelection) {
  const scopeLabel = isSelection
    ? `Selected cases (${cases.length})`
    : `All cases (${cases.length})`;
  const rows = cases.map((c) => {
    const media = c.deleted
      ? 'Evidence deleted (history preserved)'
      : [c.image, c.video, c.trace].filter(Boolean).map((p) => String(p).split('/').pop()).join(', ') || 'None';
    return (
      `<tr>` +
        `<td class="mono">${esc(c.id)}</td>` +
        `<td>${esc(c.name)}${c.error ? `<div class="err">${esc(c.error)}</div>` : ''}</td>` +
        `<td>${esc(c.type)}</td>` +
        `<td>${esc(c.status)}</td>` +
        `<td class="mono">${esc(c.duration)}</td>` +
        `<td class="mono">${esc(media)}</td>` +
      `</tr>`
    );
  }).join('');

  return (
    `<!DOCTYPE html>\n<html lang="en"><head><meta charset="utf-8">` +
    `<title>${esc(run.ticket)} ${esc(run.id)} — CaseSnap Export</title>` +
    `<style>body{font:13px/1.5 system-ui,-apple-system,sans-serif;max-width:860px;margin:28px auto;padding:0 16px;color:#18181b;background:#fff}` +
    `h1{font-size:17px;margin:0 0 6px}.meta{color:#52525b;font-size:12px;margin:0 0 16px}` +
    `table{width:100%;border-collapse:collapse;font-size:13px}th,td{text-align:left;padding:8px 10px;border-bottom:1px solid #e4e4e7;vertical-align:top}` +
    `th{font-size:11px;text-transform:uppercase;color:#71717a}.mono{font-family:ui-monospace,SFMono-Regular,Consolas,monospace;font-size:12px}.err{color:#b91c1c;font-size:12px;margin-top:2px}</style>` +
    `</head><body>` +
    `<h1>${esc(run.ticket)} · ${esc(run.title)}</h1>` +
    `<p class="meta">Run <span class="mono">${esc(run.id)}</span> · ${esc(run.status)} · <span class="mono">${esc(run.url)}</span> · ${esc(scopeLabel)}</p>` +
    `<table><thead><tr><th>ID</th><th>Test case</th><th>Type</th><th>Status</th><th>Duration</th><th>Evidence</th></tr></thead>` +
    `<tbody>${rows}</tbody></table></body></html>`
  );
}

function downloadHtmlFile(filename, html) {
  const blob = new Blob([html], { type: 'text/html;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  a.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function exportRunCasesHtml(run, cases, isSelection) {
  if (!run || !cases || cases.length === 0) return;
  const safeName = `${run.ticket}-${run.id}-preview.html`.replace(/[^A-Za-z0-9._-]+/g, '-');
  downloadHtmlFile(safeName, buildSelectedExportHtml(run, cases, isSelection));
  const count = cases.length;
  showToast(`Exported ${count} case${count === 1 ? '' : 's'} (${safeName})`);
}

function getProjectRuns() {
  if (!state.project) return [];
  return dedupeLatestByTicket(getRuns().filter((r) => r.project === state.project));
}

function normalizeProfileUrl(raw) {
  const trimmed = String(raw || '').trim();
  if (!trimmed) return '';
  const withScheme = /^[a-z][a-z0-9+.-]*:\/\//i.test(trimmed) ? trimmed : `http://${trimmed}`;
  try {
    const u = new URL(withScheme);
    const scheme = u.protocol.toLowerCase();
    if (scheme !== 'http:' && scheme !== 'https:') return '';
    const path = u.pathname && u.pathname !== '/' ? u.pathname.replace(/\/+$/, '') : '';
    return `${scheme}//${u.host}${path}`;
  } catch (_) {
    return trimmed;
  }
}

function getProjectUrls() {
  const seen = new Set();
  const urls = [];
  for (const r of getProjectRuns()) {
    const normalized = normalizeProfileUrl(r.url);
    if (normalized && !seen.has(normalized)) {
      seen.add(normalized);
      urls.push(normalized);
    }
  }
  return urls;
}

function makeCtx({ root = null, run = getActiveRun(), item = null, autoReproduce = false } = {}) {
  return {
    root,
    run,
    item,
    project: state.project,
    urls: getProjectUrls(),
    close: () => closeDetail({ userInitiated: true }),
    toast: (text) => showToast(text),
    get theme() {
      return state.theme;
    },
    setTheme: (value) => {
      applyTheme(value);
    },
    openDialog: (name) => triggerDialog(name),
    go: (hash) => go(hash),
    refresh: () => renderShell(),
    autoReproduce: Boolean(autoReproduce)
  };
}

let dialogRequestSeq = 0;
let activeDialogCleanup = null;

function closeActiveDialogs() {
  if (typeof activeDialogCleanup === 'function') {
    const fn = activeDialogCleanup;
    activeDialogCleanup = null;
    try {
      fn();
    } catch (_) {}
  }
  document.querySelectorAll('dialog[open]').forEach((dlg) => {
    try {
      dlg.close();
    } catch (_) {}
  });
}

function triggerDialog(name) {
  const dialogName = String(name || 'settings');
  closeActiveDialogs();

  const activeRun = getActiveRun();
  const activeItem = activeRun && state.selectedCaseId
    ? activeRun.cases.find((c) => c.id === state.selectedCaseId) || null
    : null;
  const ctx = makeCtx({ root: null, run: activeRun, item: activeItem, autoReproduce: false });

  if (dialogName === 'profiles') {
    const live = getLiveApi();
    if (live && typeof live.profiles === 'function') {
      const cleanup = live.profiles(activeRun);
      activeDialogCleanup = typeof cleanup === 'function' ? cleanup : null;
      return;
    }
    const cleanup = openProfiles(ctx);
    activeDialogCleanup = typeof cleanup === 'function' ? cleanup : null;
    return;
  }

  const cleanup = openDialog(dialogName, ctx);
  activeDialogCleanup = typeof cleanup === 'function' ? cleanup : null;
}

/* ==========================================================================
   Detail Panel Lifecycle (Case Detail & Coverage Detail)
   ========================================================================== */

function teardownDetail() {
  if (typeof state.detailCleanup === 'function') {
    try {
      state.detailCleanup();
    } catch (_) {}
    state.detailCleanup = null;
  }
}

function openDetail(item, { autoReproduce = false, syncHash = true, userInitiated = true } = {}) {
  const run = getActiveRun();
  if (!run || !item) return;

  const savedScroll = els.mainContent ? els.mainContent.scrollTop : 0;
  teardownDetail();

  state.selectedCaseId = item.id;
  state.detailOpen = true;
  state.detailMode = 'case';

  if (userInitiated && state.tab === 'evidence') {
    const scope = runScopeKey(run);
    state.evidenceSelectedCase.set(scope, item.id);
    state.evidenceClosedByUser.delete(scope);
  }

  els.detailPanel.setAttribute('aria-label', 'Case details');
  els.detailPanel.innerHTML = '';
  els.detailPanel.hidden = false;
  els.detailResizer.hidden = false;

  if (syncHash) {
    setHashSilently(`#${run.ticket}/${state.tab}/${item.id}`);
  }

  renderMainContent();
  if (els.mainContent) els.mainContent.scrollTop = savedScroll;

  const cleanup = mountDetail(makeCtx({
    root: els.detailPanel,
    run,
    item,
    autoReproduce: Boolean(autoReproduce)
  }));
  state.detailCleanup = typeof cleanup === 'function' ? cleanup : null;
}

function openCoverageDetail(run) {
  if (!run) return;
  const savedScroll = els.mainContent ? els.mainContent.scrollTop : 0;
  teardownDetail();

  state.selectedCaseId = null;
  state.detailOpen = true;
  state.detailMode = 'coverage';

  els.detailPanel.setAttribute('aria-label', 'Code coverage details');
  els.detailPanel.innerHTML = '';
  els.detailPanel.hidden = false;
  els.detailResizer.hidden = false;

  renderMainContent();
  if (els.mainContent) els.mainContent.scrollTop = savedScroll;

  const cleanup = mountCoverage(makeCtx({
    root: els.detailPanel,
    run
  }));
  state.detailCleanup = typeof cleanup === 'function' ? cleanup : null;
}

function closeDetail({ syncHash = true, userInitiated = false } = {}) {
  if (!state.detailOpen && !state.detailCleanup) return;
  const savedScroll = els.mainContent ? els.mainContent.scrollTop : 0;
  const run = getActiveRun();

  teardownDetail();

  if (userInitiated && state.tab === 'evidence' && run) {
    state.evidenceClosedByUser.add(runScopeKey(run));
  }

  state.detailOpen = false;
  state.detailMode = null;
  els.detailPanel.innerHTML = '';
  els.detailPanel.hidden = true;
  els.detailResizer.hidden = true;

  if (syncHash && run) {
    setHashSilently(`#${run.ticket}/${state.tab}`);
  }

  renderMainContent();
  if (els.mainContent) els.mainContent.scrollTop = savedScroll;
}

function maybeAutoSelectEvidence(run) {
  if (!run || isMobileViewport()) return;
  const scope = runScopeKey(run);
  if (state.evidenceClosedByUser.has(scope)) return;

  const prevId = state.evidenceSelectedCase.get(scope);
  if (prevId) {
    const prev = run.cases.find((c) => c.id === prevId);
    if (prev) {
      openDetail(prev, { autoReproduce: false, syncHash: false, userInitiated: false });
      return;
    }
  }

  const firstFailed = run.cases.find((c) => statusKey(c.status) === 'failed')
    || run.cases.find((c) => statusKey(c.status) === 'blocked');
  if (firstFailed) {
    openDetail(firstFailed, { autoReproduce: false, syncHash: false, userInitiated: false });
  }
}

/* ==========================================================================
   Hash Routing
   ========================================================================== */

function setHashSilently(hash) {
  const normalized = hash.startsWith('#') ? hash : `#${hash}`;
  if (window.location.hash === normalized) return;
  state.suppressHash = true;
  try {
    window.history.replaceState(null, '', normalized);
  } catch (_) {
    window.location.hash = normalized;
  }
  window.setTimeout(() => {
    state.suppressHash = false;
  }, 0);
}

function go(hash) {
  const normalized = String(hash || '#AUTH-123/pipeline').startsWith('#')
    ? String(hash || '#AUTH-123/pipeline')
    : `#${hash}`;

  if (window.location.hash !== normalized) {
    state.suppressHash = true;
    try {
      window.history.pushState(null, '', normalized);
    } catch (_) {
      window.location.hash = normalized;
    }
    window.setTimeout(() => {
      state.suppressHash = false;
    }, 0);
  }
  applyHashRoute(normalized);
}

function applyHashRoute(rawHash) {
  const clean = String(rawHash || '').replace(/^#\/?/, '').trim();
  const lower = clean.toLowerCase();
  const availableRuns = dedupeLatestByTicket(getRuns());

  if (
    lower === 'settings' ||
    lower === 'installer' ||
    lower === 'tray' ||
    lower === 'profiles'
  ) {
    if (!state.project && availableRuns[0]) {
      state.project = availableRuns[0].project;
      state.activeTicket = availableRuns[0].ticket;
      state.activeRevision = availableRuns[0].id;
    }
    renderShell();
    triggerDialog(lower);
    return;
  }

  closeActiveDialogs();

  if (lower === 'empty' || availableRuns.length === 0) {
    state.project = '';
    state.selectedStageId = null;
    state.pendingDeleteIds = null;
    closeDetail({ syncHash: false });
    renderShell();
    return;
  }

  if (!clean) {
    const first = availableRuns[0];
    state.project = first.project;
    state.activeTicket = first.ticket;
    state.activeRevision = first.id;
    state.tab = 'pipeline';
    state.filter = 'all';
    state.selectedStageId = null;
    state.pendingDeleteIds = null;
    closeDetail({ syncHash: false });
    renderShell();
    return;
  }

  const parts = clean.split('/').filter(Boolean);
  const ticketRaw = decodeURIComponent(parts[0] || '').toUpperCase();
  const matchedRun = availableRuns.find((r) => r.ticket.toUpperCase() === ticketRaw) || availableRuns[0];

  const runChanged = state.activeTicket !== matchedRun.ticket || !state.project;
  state.project = matchedRun.project;
  state.activeTicket = matchedRun.ticket;
  if (runChanged) {
    state.activeRevision = matchedRun.id;
    state.filter = 'all';
    state.caseQuery = '';
    state.selectedStageId = null;
    state.checkedCases.clear();
    state.pendingDeleteIds = null;
  }

  const tabPart = (parts[1] || 'pipeline').toLowerCase();
  state.tab = tabPart === 'evidence' ? 'evidence' : 'pipeline';

  const activeRun = getActiveRun() || matchedRun;
  const casePart = parts[2] ? decodeURIComponent(parts[2]).toUpperCase() : '';
  const targetCase = casePart
    ? activeRun.cases.find((c) => c.id.toUpperCase() === casePart) || null
    : null;

  if (targetCase) {
    renderShell();
    openDetail(targetCase, { autoReproduce: false, syncHash: false, userInitiated: true });
  } else {
    closeDetail({ syncHash: false });
    renderShell();
    if (state.tab === 'evidence') {
      maybeAutoSelectEvidence(activeRun);
    }
  }
}

/* ==========================================================================
   Rendering: Sidebar, Topbar, Subbar, Grouped Pipeline & Evidence, Activity
   ========================================================================== */

function syncProjectOptions() {
  const live = getLiveApi();
  if (!live || !Array.isArray(live.runs)) return;
  const projects = [];
  const seen = new Set();
  for (const r of live.runs) {
    const p = String(r?.project || '').trim();
    if (p && !seen.has(p)) {
      seen.add(p);
      projects.push(p);
    }
  }
  const currentValues = Array.from(els.projectSelect.options).map((o) => o.value);
  const nextValues = [...projects, ''];
  if (currentValues.length === nextValues.length && currentValues.every((v, i) => v === nextValues[i])) {
    return;
  }
  els.projectSelect.innerHTML =
    projects.map((p) => `<option value="${esc(p)}">${esc(p)}</option>`).join('') +
    `<option value="">Empty Workspace</option>`;
}

function renderShell() {
  syncProjectOptions();
  els.projectSelect.value = state.project;
  renderSidebarRuns();
  renderTopbar();
  renderSubbar();
  renderMainContent();
  renderActivityBar();
}

function renderSidebarRuns() {
  if (!state.project) {
    els.sidebarRuns.innerHTML = `<div class="sidebar-empty rail-hide">No tickets in empty workspace</div>`;
    return;
  }

  const runs = getProjectRuns();
  if (runs.length === 0) {
    els.sidebarRuns.innerHTML = `<div class="sidebar-empty rail-hide">No tickets</div>`;
    return;
  }

  els.sidebarRuns.innerHTML = runs.map((r) => {
    const active = r.ticket === state.activeTicket;
    return (
      `<button type="button" class="run-row${active ? ' is-active' : ''}" data-run-ticket="${esc(r.ticket)}" title="${esc(`${r.ticket} · ${r.title} (${r.status})`)}">` +
        `<span class="run-row-icon">${statusIconHtml(r.status, 14)}</span>` +
        `<span class="run-row-body">` +
          `<span class="run-row-top">` +
            `<span class="run-row-ticket mono">${esc(r.ticket)}</span>` +
            `<span class="run-row-state">${esc(r.status)}</span>` +
          `</span>` +
          `<span class="run-row-title">${esc(r.title)}</span>` +
        `</span>` +
      `</button>`
    );
  }).join('');
}

function renderTopbar() {
  const run = getActiveRun();

  if (!run) {
    els.topbarBreadcrumb.innerHTML =
      `<span class="crumb-ticket mono">Workspace</span>` +
      `<span class="crumb-sep">/</span>` +
      `<span class="crumb-title">Empty Workspace</span>`;
    return;
  }

  const sk = statusKey(run.status);
  els.topbarBreadcrumb.innerHTML =
    `<span class="crumb-ticket mono">${esc(run.ticket)}</span>` +
    `<span class="crumb-sep">/</span>` +
    `<span class="crumb-title">${esc(run.title)}</span>` +
    `<span class="status-pill is-${esc(sk)}"><span class="pill-dot" aria-hidden="true"></span>${esc(run.status)}</span>`;
}

function renderSubbar() {
  const run = getActiveRun();
  if (!run) {
    els.subbar.hidden = true;
    return;
  }

  els.subbar.hidden = false;
  const counts = computeRunCounts(run);
  const issuesCount = counts.failed + counts.blocked;

  els.navPipeline.classList.toggle('is-active', state.tab === 'pipeline');
  els.navPipeline.setAttribute('aria-selected', state.tab === 'pipeline' ? 'true' : 'false');
  els.tabPipelineCount.textContent = String(counts.total);

  els.navEvidence.classList.toggle('is-active', state.tab === 'evidence');
  els.navEvidence.setAttribute('aria-selected', state.tab === 'evidence' ? 'true' : 'false');
  els.tabEvidenceCount.textContent = issuesCount > 0 ? `${issuesCount}` : String(counts.media || counts.total);

  const currentRev = (run.revisions || []).find((r) => r.id === state.activeRevision);
  const dur = currentRev ? currentRev.duration : run.duration;
  const accountLabel = resolveAccountLabel(run);

  els.envMeta.innerHTML =
    `<span class="env-meta-item" title="Target environment">${icon('globe', 13)}<span class="mono">${esc(run.url)}</span></span>` +
    `<button type="button" class="toolbar-btn" data-testid="profiles-open" data-action="open-profiles" title="Active account for ${esc(run.url)}: ${esc(accountLabel)}" aria-label="Active account for ${esc(run.url)}: ${esc(accountLabel)}">${icon('user', 12)}<span>${esc(accountLabel)}</span></button>` +
    `<span class="env-meta-sep" aria-hidden="true">·</span>` +
    `<span class="env-meta-item" title="Run duration">${icon('clock', 13)}<span class="mono">${esc(dur)}</span></span>` +
    `<span class="env-meta-sep" aria-hidden="true">·</span>` +
    `<span class="env-meta-item" title="Acceptance criteria coverage"><span class="mono">AC ${esc(run.acCovered)}/${esc(run.acTotal)}</span></span>`;
}

function renderMainContent() {
  const run = getActiveRun();
  if (!run) {
    renderEmptyWorkspace();
    return;
  }
  if (state.tab === 'evidence') {
    renderEvidenceView(run);
  } else {
    renderPipelineView(run);
  }
}

function renderEmptyWorkspace() {
  els.mainContent.innerHTML =
    `<section class="empty-workspace" aria-labelledby="empty-heading">` +
      `<div class="empty-logo">${icon('casesnap', 20)}</div>` +
      `<h1 id="empty-heading">No runs in this workspace</h1>` +
      `<p>Connect your AI agent to <strong>casesnap-mcp</strong> to stream pipeline progress and browser evidence here, or open a simulated run.</p>` +
      `<div class="prompt-card">` +
        `<div class="prompt-card-head">` +
          `<span>Sample agent prompt</span>` +
          `<button type="button" class="btn-subtle" data-action="copy-sample-prompt">${icon('copy', 12)}<span>Copy</span></button>` +
        `</div>` +
        `<pre>${esc(SAMPLE_PROMPT)}</pre>` +
      `</div>` +
      `<div class="empty-actions">` +
        `<button type="button" class="btn-subtle" data-action="load-sample-run">${icon('arrow-up-right', 14)}<span>Open AUTH-123 sample</span></button>` +
      `</div>` +
    `</section>`;
}

function renderGroupHeaderHtml(group, expanded) {
  const countParts = [];
  if (group.counts.failed > 0) countParts.push(`<span class="grp-stat ink-red">${esc(group.counts.failed)} failed</span>`);
  if (group.counts.blocked > 0) countParts.push(`<span class="grp-stat ink-amber">${esc(group.counts.blocked)} blocked</span>`);
  if (group.counts.running > 0) countParts.push(`<span class="grp-stat ink-blue">${esc(group.counts.running)} running</span>`);
  if (group.counts.pending > 0) countParts.push(`<span class="grp-stat ink-muted">${esc(group.counts.pending)} pending</span>`);
  if (group.counts.passed > 0) countParts.push(`<span class="grp-stat ink-green">${esc(group.counts.passed)} passed</span>`);

  const testLabel = group.counts.total === 1 ? '1 test' : `${group.counts.total} tests`;

  return (
    `<button type="button" class="group-header${expanded ? ' is-expanded' : ''}" data-group-toggle="${esc(group.key)}" data-testid="${esc(group.testid)}" aria-expanded="${expanded ? 'true' : 'false'}">` +
      `<span class="group-chevron btn-ico">${icon(expanded ? 'chevron-down' : 'chevron-right', 14)}</span>` +
      `<span class="group-type-ico btn-ico">${icon(group.icon, 14)}</span>` +
      `<span class="group-title">${esc(group.label)}</span>` +
      `<span class="group-total mono">${esc(testLabel)}</span>` +
      `<span class="group-stats">${countParts.join('')}</span>` +
      `<span class="group-dur mono">${esc(group.duration)}</span>` +
    `</button>`
  );
}

function renderPipelineRowHtml(item) {
  const k = statusKey(item.status);
  const isSel = state.selectedCaseId === item.id && state.detailOpen && state.detailMode === 'case';
  const reproAllowed = canReproduce(item) && !state.detailOpen;

  return (
    `<div class="grp-case-row is-${esc(k)}${isSel ? ' is-selected' : ''}" data-case-id="${esc(item.id)}" data-testid="case-${esc(item.id)}" role="button" tabindex="0">` +
      `<span class="grp-case-status">${statusIconHtml(item.status, 14)}</span>` +
      `<span class="grp-case-id mono">${esc(item.id)}</span>` +
      `<div class="grp-case-main">` +
        `<div class="case-name-main">` +
          `<span class="case-title">${esc(item.name)}</span>` +
          (item.ac ? `<span class="case-ac mono">${esc(item.ac)}</span>` : '') +
          (item.deleted ? `<span class="case-deleted-tag">Evidence deleted</span>` : '') +
        `</div>` +
        (item.error ? `<div class="case-sub-error">${esc(item.error)}</div>` : '') +
      `</div>` +
      `<span class="grp-case-dur mono">${esc(item.duration)}</span>` +
      `<div class="row-actions">` +
        (reproAllowed
          ? `<button type="button" class="repro-btn" data-action="reproduce-case" data-case-id="${esc(item.id)}" data-testid="reproduce" title="Reproduce ${esc(item.id)} in visible browser">${icon('play', 12)}<span>Reproduce</span></button>`
          : '') +
        `<span class="secondary-actions">` +
          (item.error
            ? `<button type="button" class="row-icon-btn" data-action="copy-error" data-case-id="${esc(item.id)}" title="Copy error summary" aria-label="Copy error summary">${icon('copy', 13)}</button>`
            : '') +
          `<button type="button" class="row-icon-btn" data-action="view-case" data-case-id="${esc(item.id)}" title="Inspect details" aria-label="Inspect ${esc(item.id)}">${icon('chevron-right', 14)}</button>` +
        `</span>` +
      `</div>` +
    `</div>`
  );
}

function renderPipelineView(run) {
  const counts = computeRunCounts(run);
  const completed = isRunComplete(run);

  // Reset active filter if it is hidden on a completed run
  if (completed && state.filter !== 'all') {
    const activeCount = counts[state.filter] ?? 0;
    if (activeCount === 0) state.filter = 'all';
  }

  const total = Math.max(counts.total, 1);
  const pctPassed = (counts.passed / total) * 100;
  const pctFailed = (counts.failed / total) * 100;
  const pctBlocked = (counts.blocked / total) * 100;
  const pctRunning = (counts.running / total) * 100;

  const q = state.caseQuery.trim().toLowerCase();
  const visibleCases = run.cases.filter((c) => {
    const k = statusKey(c.status);
    if (state.filter !== 'all' && k !== state.filter) return false;
    if (q) {
      const hay = `${c.id} ${c.name} ${c.type} ${c.error || ''} ${c.ac || ''}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  const statItems = [
    `<span class="stat-primary mono">${esc(counts.completed)}/${esc(counts.total)} completed</span>`
  ];
  if (counts.passed > 0 || counts.total === 0) {
    statItems.push(`<span class="stat-item">${statusIconHtml('Passed', 13)}<span>${esc(counts.passed)} passed</span></span>`);
  }
  if (counts.failed > 0) {
    statItems.push(`<span class="stat-item">${statusIconHtml('Failed', 13)}<span>${esc(counts.failed)} failed</span></span>`);
  }
  if (counts.blocked > 0) {
    statItems.push(`<span class="stat-item">${statusIconHtml('Blocked', 13)}<span>${esc(counts.blocked)} blocked</span></span>`);
  }
  if (counts.running > 0) {
    statItems.push(`<span class="stat-item">${statusIconHtml('Running', 13)}<span>${esc(counts.running)} running</span></span>`);
  }
  if (counts.pending > 0) {
    statItems.push(`<span class="stat-item stat-muted">${statusIconHtml('Pending', 13)}<span>${esc(counts.pending)} pending</span></span>`);
  }

  const covBtnHtml = typeof coverageSummary === 'function' ? String(coverageSummary(run) || '') : '';
  if (covBtnHtml) {
    statItems.push(covBtnHtml);
  }

  const stageHtml = [];
  (run.stages || []).forEach((st, idx) => {
    if (idx > 0) stageHtml.push(`<span class="stage-link" aria-hidden="true"></span>`);
    const selected = state.selectedStageId === st.id;
    const pending = statusKey(st.status) === 'pending';
    stageHtml.push(
      `<button type="button" class="stage-node${selected ? ' is-selected' : ''}${pending ? ' is-pending' : ''}" data-stage-id="${esc(st.id)}" aria-pressed="${selected ? 'true' : 'false'}">` +
        `${statusIconHtml(st.status, 13)}` +
        `<span>${esc(st.label)}</span>` +
      `</button>`
    );
  });

  const activeStage = (run.stages || []).find((s) => s.id === state.selectedStageId) || null;

  const allChips = [
    { key: 'all', label: 'All', count: counts.total, testid: 'filter-all', dot: '' },
    { key: 'failed', label: 'Failed', count: counts.failed, testid: 'filter-failed', dot: counts.failed > 0 ? 'is-failed' : '' },
    { key: 'blocked', label: 'Blocked', count: counts.blocked, testid: 'filter-blocked', dot: counts.blocked > 0 ? 'is-blocked' : '' },
    { key: 'running', label: 'Running', count: counts.running, testid: 'filter-running', dot: counts.running > 0 ? 'is-running' : '' },
    { key: 'passed', label: 'Passed', count: counts.passed, testid: 'filter-passed', dot: '' }
  ];

  // Hide zero-count status filters when run is complete
  const visibleChips = allChips.filter((ch) => ch.key === 'all' || !completed || ch.count > 0);

  const chipsHtml = visibleChips.map((ch) =>
    `<button type="button" class="chip${state.filter === ch.key ? ' is-active' : ''}" data-filter="${esc(ch.key)}" data-testid="${esc(ch.testid)}" aria-pressed="${state.filter === ch.key ? 'true' : 'false'}">` +
      (ch.dot ? `<span class="chip-dot ${esc(ch.dot)}" aria-hidden="true"></span>` : '') +
      `<span>${esc(ch.label)}</span>` +
      `<span class="chip-count mono">${esc(ch.count)}</span>` +
    `</button>`
  ).join('');

  const waitingNotice = statusKey(run.status) === 'waiting'
    ? `<div class="waiting-strip">` +
        `<div class="waiting-strip-left">${icon('bot', 15)}<span>Waiting for connected AI agent to execute registered cases for <strong class="mono">${esc(run.ticket)}</strong>.</span></div>` +
        `<button type="button" class="btn-subtle" data-action="copy-agent-resume">${icon('copy', 12)}<span>Copy resume prompt</span></button>` +
      `</div>`
    : '';

  const groups = buildCaseGroups(visibleCases);
  const forceOpen = Boolean(q || state.filter !== 'all');

  const groupsHtml = groups.map((group) => {
    const expanded = isGroupExpanded(state.groupExpansion, run, 'pipeline', group, forceOpen);
    return (
      `<section class="case-group" data-group-key="${esc(group.key)}" aria-label="${esc(group.label)}">` +
        renderGroupHeaderHtml(group, expanded) +
        (expanded
          ? `<div class="group-body">${group.cases.map(renderPipelineRowHtml).join('')}</div>`
          : '') +
      `</section>`
    );
  }).join('');

  els.mainContent.innerHTML =
    `<section class="view-stack" aria-label="Pipeline">` +
      `<div class="summary-block">` +
        `<div class="summary-line">` +
          `<div class="summary-stats">${statItems.join('')}</div>` +
          `<span class="stat-muted mono" style="font-size:12px;">${esc(run.acCovered)}/${esc(run.acTotal)} AC covered</span>` +
        `</div>` +
        `<div class="progress-track" role="progressbar" aria-label="Test completion" aria-valuenow="${esc(counts.completed)}" aria-valuemin="0" aria-valuemax="${esc(counts.total)}">` +
          (pctPassed > 0 ? `<div class="progress-seg is-passed" style="width:${pctPassed}%"></div>` : '') +
          (pctFailed > 0 ? `<div class="progress-seg is-failed" style="width:${pctFailed}%"></div>` : '') +
          (pctBlocked > 0 ? `<div class="progress-seg is-blocked" style="width:${pctBlocked}%"></div>` : '') +
          (pctRunning > 0 ? `<div class="progress-seg is-running" style="width:${pctRunning}%"></div>` : '') +
        `</div>` +
      `</div>` +

      `<div class="stages-wrap">` +
        `<div class="stages-strip" role="group" aria-label="Workflow stages">${stageHtml.join('')}</div>` +
        (activeStage
          ? `<div class="stage-detail">` +
              `<span><strong>${esc(activeStage.label)}</strong> · ${esc(activeStage.note)}</span>` +
              `<div class="stage-detail-actions">` +
                (activeStage.id === 'report'
                  ? `<button type="button" class="btn-subtle" data-action="export-report" data-testid="export-report"${run.cases.length === 0 ? ' disabled' : ''}>${icon('download', 13)}<span>Export report</span></button>`
                  : '') +
                `<button type="button" class="row-icon-btn" data-action="close-stage" aria-label="Close stage note">${icon('x', 13)}</button>` +
              `</div>` +
            `</div>`
          : '') +
      `</div>` +

      waitingNotice +

      `<div class="controls-row">` +
        `<div class="filter-chips" role="group" aria-label="Filter by status">${chipsHtml}</div>` +
        `<div class="inline-filter">` +
          `<div class="group-bulk-actions" role="group" aria-label="Group expansion">` +
            `<button type="button" class="compact-action-btn" data-action="expand-all" data-testid="expand-all" title="Expand all groups">Expand all</button>` +
            `<button type="button" class="compact-action-btn" data-action="collapse-all" data-testid="collapse-all" title="Collapse all groups">Collapse all</button>` +
          `</div>` +
          `<div class="inline-search-wrap">` +
            `<span class="search-icon">${icon('search', 12)}</span>` +
            `<label class="sr-only" for="case-search">Filter test cases</label>` +
            `<input type="search" id="case-search" class="inline-search" placeholder="Filter cases…" value="${esc(state.caseQuery)}" autocomplete="off">` +
          `</div>` +
        `</div>` +
      `</div>` +

      `<div class="groups-stack">` +
        (groups.length > 0
          ? groupsHtml
          : `<div class="table-empty">No cases match the active filter.<button type="button" class="link-inline" data-action="reset-filters">Show all</button></div>`) +
      `</div>` +
    `</section>`;
}

function renderArtifactIndicators(item) {
  if (item.deleted) {
    return `<span class="ev-artifact-pill is-muted">${icon('trash-2', 11)}<span>Deleted</span></span>`;
  }
  const tags = [];
  if (item.image) tags.push(`<span class="ev-artifact-pill" title="Screenshot">${icon('image', 11)}<span>Shot</span></span>`);
  if (item.video) tags.push(`<span class="ev-artifact-pill" title="Replay video">${icon('video', 11)}<span>Video</span></span>`);
  if (item.trace) tags.push(`<span class="ev-artifact-pill" title="Playwright trace">${icon('activity', 11)}<span>Trace</span></span>`);
  return tags.join('');
}

function renderEvidenceRowHtml(item, { inCluster = false } = {}) {
  const k = statusKey(item.status);
  const isSel = state.selectedCaseId === item.id && state.detailOpen && state.detailMode === 'case';
  const isChecked = state.checkedCases.has(item.id);
  const hasImage = Boolean(item.image && !item.deleted);
  const reproAllowed = canReproduce(item) && !state.detailOpen;
  const artifactsHtml = renderArtifactIndicators(item);

  return (
    `<article class="ev-row is-${esc(k)}${isSel ? ' is-selected' : ''}${inCluster ? ' is-clustered' : ''}" data-case-id="${esc(item.id)}" data-testid="case-${esc(item.id)}" tabindex="0">` +
      `<input type="checkbox" class="ev-check" data-action="toggle-check" data-case-id="${esc(item.id)}"${isChecked ? ' checked' : ''} aria-label="Select ${esc(item.id)}">` +
      (hasImage
        ? `<img class="ev-thumb" src="${esc(item.image)}" alt="${esc(`${item.id} screenshot`)}" loading="lazy">`
        : '') +
      `<div class="ev-body">` +
        `<div class="ev-head">` +
          `${statusIconHtml(item.status, 14)}` +
          `<span class="ev-id mono">${esc(item.id)}</span>` +
          `<span class="ev-name">${esc(item.name)}</span>` +
        `</div>` +
        (!inCluster && item.error ? `<div class="ev-error">${esc(item.error)}</div>` : '') +
      `</div>` +
      `<div class="ev-trail">` +
        (artifactsHtml ? `<div class="ev-artifacts">${artifactsHtml}</div>` : '') +
        `<span class="ev-dur mono">${esc(item.duration)}</span>` +
        `<div class="ev-actions">` +
          (reproAllowed
            ? `<button type="button" class="repro-btn ev-repro-hover" data-action="reproduce-case" data-case-id="${esc(item.id)}" data-testid="reproduce" title="Reproduce ${esc(item.id)}">${icon('play', 12)}<span>Reproduce</span></button>`
            : '') +
          `<button type="button" class="row-icon-btn secondary-actions" data-action="view-case" data-case-id="${esc(item.id)}" title="Inspect ${esc(item.id)}" aria-label="Inspect ${esc(item.id)}">${icon('chevron-right', 14)}</button>` +
        `</div>` +
      `</div>` +
    `</article>`
  );
}

function renderEvidenceGroupBodyHtml(run, group) {
  const entries = partitionEvidenceClusters(group.cases);
  const scope = runScopeKey(run);

  return entries.map((entry) => {
    if (entry.kind === 'case') {
      return renderEvidenceRowHtml(entry.item);
    }
    const clusterStateKey = `${scope}:${entry.key}`;
    const expanded = state.clusterExpansion.has(clusterStateKey)
      ? state.clusterExpansion.get(clusterStateKey)
      : true;
    const sk = statusKey(entry.status);

    return (
      `<div class="failure-cluster is-${esc(sk)}">` +
        `<button type="button" class="cluster-header" data-cluster-toggle="${esc(entry.key)}" aria-expanded="${expanded ? 'true' : 'false'}">` +
          `<span class="group-chevron btn-ico">${icon(expanded ? 'chevron-down' : 'chevron-right', 13)}</span>` +
          `${statusIconHtml(entry.status, 13)}` +
          `<span class="cluster-reason">${esc(entry.reason)}</span>` +
          `<span class="cluster-count mono">· ${esc(entry.cases.length)} affected</span>` +
          `<span class="cluster-code mono">${esc(entry.errorCode)}</span>` +
        `</button>` +
        (expanded
          ? `<div class="cluster-body">${entry.cases.map((c) => renderEvidenceRowHtml(c, { inCluster: true })).join('')}</div>`
          : '') +
      `</div>`
    );
  }).join('');
}

function renderEvidenceView(run) {
  const counts = computeRunCounts(run);
  const activeFilter = getEvidenceFilter(run);
  const q = state.caseQuery.trim().toLowerCase();

  const visible = run.cases.filter((item) => {
    if (activeFilter === 'issues') {
      const k = statusKey(item.status);
      if (k !== 'failed' && k !== 'blocked') return false;
    } else if (activeFilter === 'media') {
      if (!hasArtifact(item)) return false;
    }
    if (q) {
      const hay = `${item.id} ${item.name} ${item.type} ${item.error || ''} ${item.errorCode || ''}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  const selectedIds = [...state.checkedCases].filter((id) => run.cases.some((c) => c.id === id));
  const deletableSelected = selectedIds.filter((id) => {
    const item = run.cases.find((c) => c.id === id);
    return item && hasArtifact(item);
  });

  const confirmHtml = state.pendingDeleteIds && state.pendingDeleteIds.length > 0
    ? `<div class="confirm-bar" role="alertdialog" aria-label="Confirm evidence deletion">` +
        `<span>Delete simulated evidence files for <strong class="mono">${esc(state.pendingDeleteIds.join(', '))}</strong>? Test status and verdict stay intact.</span>` +
        `<div class="confirm-bar-actions">` +
          `<button type="button" class="btn-subtle" data-action="cancel-delete">Cancel</button>` +
          `<button type="button" class="btn-danger-solid" data-action="confirm-delete">Delete files</button>` +
        `</div>` +
      `</div>`
    : '';

  const evFilters = [
    { key: 'issues', label: 'Issues', count: counts.failed + counts.blocked, testid: 'issues' },
    { key: 'media', label: 'With media', count: counts.media, testid: 'with-media' },
    { key: 'all', label: 'All', count: counts.total, testid: 'evidence-all' }
  ].filter((f) => f.key === 'all' || f.count > 0);

  const groups = buildCaseGroups(visible);
  const forceOpen = Boolean(q);
  const evBucket = state.groupExpansion.get(`${run.ticket}:${run.id}:evidence`);

  const groupsHtml = groups.map((group) => {
    const expanded = !forceOpen && activeFilter === 'media' && (!evBucket || !evBucket.has(group.key))
      ? true
      : isGroupExpanded(state.groupExpansion, run, 'evidence', group, forceOpen);
    return (
      `<section class="case-group" data-group-key="${esc(group.key)}" aria-label="${esc(group.label)}">` +
        renderGroupHeaderHtml(group, expanded) +
        (expanded
          ? `<div class="group-body">${renderEvidenceGroupBodyHtml(run, group)}</div>`
          : '') +
      `</section>`
    );
  }).join('');

  els.mainContent.innerHTML =
    `<section class="view-stack" aria-label="Evidence">` +
      `<div class="ev-toolbar">` +
        `<div class="ev-toolbar-left">` +
          `<div class="filter-chips" role="group" aria-label="Filter evidence">` +
            evFilters.map((f) =>
              `<button type="button" class="chip${activeFilter === f.key ? ' is-active' : ''}" data-ev-filter="${esc(f.key)}" data-testid="${esc(f.testid)}" aria-pressed="${activeFilter === f.key ? 'true' : 'false'}">` +
                `<span>${esc(f.label)}</span>` +
                `<span class="chip-count mono">${esc(f.count)}</span>` +
              `</button>`
            ).join('') +
          `</div>` +
        `</div>` +
        `<div class="ev-toolbar-right">` +
          `<div class="group-bulk-actions" role="group" aria-label="Group expansion">` +
            `<button type="button" class="compact-action-btn" data-action="expand-all" data-testid="expand-all">Expand all</button>` +
            `<button type="button" class="compact-action-btn" data-action="collapse-all" data-testid="collapse-all">Collapse all</button>` +
          `</div>` +
          `<div class="inline-search-wrap">` +
            `<span class="search-icon">${icon('search', 12)}</span>` +
            `<label class="sr-only" for="case-search">Filter evidence cases</label>` +
            `<input type="search" id="case-search" class="inline-search" placeholder="Filter evidence…" value="${esc(state.caseQuery)}" autocomplete="off">` +
          `</div>` +
          (selectedIds.length > 0
            ? `<button type="button" class="btn-subtle" data-action="export-selected">${icon('download', 13)}<span>Export selected (${selectedIds.length})</span></button>` +
              `<button type="button" class="btn-danger-outline" data-action="request-delete-bulk"${deletableSelected.length === 0 ? ' disabled' : ''}>${icon('trash-2', 13)}<span>Delete selected (${deletableSelected.length})</span></button>`
            : '') +
        `</div>` +
      `</div>` +

      confirmHtml +

      `<div class="groups-stack">` +
        (groups.length > 0
          ? groupsHtml
          : `<div class="table-empty">No cases match this evidence filter.<button type="button" class="link-inline" data-action="reset-ev-filter">Show all</button></div>`) +
      `</div>` +
    `</section>`;
}

function renderActivityBar() {
  const run = getActiveRun();
  const isLive = Boolean(run && (statusKey(run.status) === 'running' || statusKey(run.status) === 'waiting'));

  if (!isLive) {
    els.activityBar.hidden = true;
    els.activityBar.innerHTML = '';
    return;
  }

  const sk = statusKey(run.status);
  els.activityBar.hidden = false;
  els.activityBar.innerHTML =
    `<div class="activity-left">` +
      `<span class="activity-dot is-${esc(sk)}" aria-hidden="true"></span>` +
      `<span class="activity-text">${esc(run.activity)}</span>` +
    `</div>`;
}

/* ==========================================================================
   Sidebar Collapse / Mobile Drawer & Detail Panel Resizer
   ========================================================================== */

function isMobileViewport() {
  return window.innerWidth <= 780;
}

function toggleSidebar() {
  if (isMobileViewport()) {
    state.drawerOpen = !state.drawerOpen;
    els.appShell.classList.toggle('is-drawer-open', state.drawerOpen);
    els.sidebarBackdrop.hidden = !state.drawerOpen;
    els.btnSidebarToggle.setAttribute('aria-expanded', state.drawerOpen ? 'true' : 'false');
  } else {
    state.sidebarCollapsed = !state.sidebarCollapsed;
    els.appShell.classList.toggle('is-collapsed', state.sidebarCollapsed);
    els.btnSidebarToggle.setAttribute('aria-expanded', state.sidebarCollapsed ? 'false' : 'true');
  }
}

function closeMobileDrawer() {
  if (!state.drawerOpen) return;
  state.drawerOpen = false;
  els.appShell.classList.remove('is-drawer-open');
  els.sidebarBackdrop.hidden = true;
  els.btnSidebarToggle.setAttribute('aria-expanded', 'false');
}

function setupDetailResizer() {
  let dragging = false;

  els.detailResizer.addEventListener('pointerdown', (e) => {
    if (els.detailPanel.hidden) return;
    dragging = true;
    els.detailResizer.classList.add('is-dragging');
    els.detailResizer.setPointerCapture(e.pointerId);
    document.body.style.userSelect = 'none';
    document.body.style.cursor = 'col-resize';
  });

  els.detailResizer.addEventListener('pointermove', (e) => {
    if (!dragging) return;
    const width = Math.max(320, Math.min(620, window.innerWidth - e.clientX));
    document.documentElement.style.setProperty('--detail-w', `${width}px`);
  });

  const endDrag = () => {
    if (!dragging) return;
    dragging = false;
    els.detailResizer.classList.remove('is-dragging');
    document.body.style.userSelect = '';
    document.body.style.cursor = '';
  };

  els.detailResizer.addEventListener('pointerup', endDrag);
  els.detailResizer.addEventListener('pointercancel', endDrag);
}

/* ==========================================================================
   Helper: Re-render Main Content While Preserving Scroll & Focus
   ========================================================================== */

function rerenderMainPreservingFocus(focusSelector) {
  const savedScroll = els.mainContent ? els.mainContent.scrollTop : 0;
  renderMainContent();
  if (els.mainContent) els.mainContent.scrollTop = savedScroll;
  if (focusSelector) {
    const target = els.mainContent.querySelector(focusSelector);
    if (target && typeof target.focus === 'function') {
      target.focus({ preventScroll: true });
    }
  }
}

/* ==========================================================================
   Event Wiring
   ========================================================================== */

function bindEvents() {
  // Project switcher
  els.projectSelect.addEventListener('change', () => {
    const val = els.projectSelect.value;
    if (!val) {
      go('#empty');
      return;
    }
    state.project = val;
    const firstRun = dedupeLatestByTicket(getRuns()).find((r) => r.project === val);
    if (firstRun) {
      go(`#${firstRun.ticket}/pipeline`);
    } else {
      go('#empty');
    }
  });

  // Sidebar ticket clicks
  els.sidebarRuns.addEventListener('click', (e) => {
    const btn = e.target.closest('[data-run-ticket]');
    if (!btn) return;
    const ticket = btn.getAttribute('data-run-ticket');
    closeMobileDrawer();
    go(`#${ticket}/${state.tab}`);
  });

  // Sidebar Settings button
  els.btnSettings.addEventListener('click', () => {
    closeMobileDrawer();
    triggerDialog('settings');
  });

  // Sidebar toggle & mobile backdrop
  els.btnSidebarToggle.addEventListener('click', toggleSidebar);
  els.sidebarBackdrop.addEventListener('click', closeMobileDrawer);

  // Business tabs
  els.navPipeline.addEventListener('click', () => {
    const run = getActiveRun();
    if (!run) return;
    go(`#${run.ticket}/pipeline`);
  });

  els.navEvidence.addEventListener('click', () => {
    const run = getActiveRun();
    if (!run) return;
    go(`#${run.ticket}/evidence`);
  });

  // Active account button next to env URL
  els.envMeta.addEventListener('click', (e) => {
    const btn = e.target.closest('[data-action="open-profiles"]');
    if (!btn) return;
    triggerDialog('profiles');
  });

  // Delegated Main Workspace Events
  els.mainContent.addEventListener('click', async (e) => {
    const run = getActiveRun();

    // Coverage summary button -> opens right detail panel with coverage-panel
    const covBtn = e.target.closest('[data-testid="coverage"]');
    if (covBtn && run) {
      openCoverageDetail(run);
      return;
    }

    // Group expand / collapse toggle
    const groupBtn = e.target.closest('[data-group-toggle]');
    if (groupBtn && run) {
      const groupKey = groupBtn.getAttribute('data-group-toggle');
      const testid = groupBtn.getAttribute('data-testid');
      const currentlyExpanded = groupBtn.getAttribute('aria-expanded') === 'true';
      setGroupExpanded(state.groupExpansion, run, state.tab, groupKey, !currentlyExpanded);
      rerenderMainPreservingFocus(`[data-testid="${testid}"]`);
      return;
    }

    // Expand all / Collapse all groups
    const expandAllBtn = e.target.closest('[data-action="expand-all"]');
    if (expandAllBtn && run) {
      const groups = buildCaseGroups(run.cases);
      setAllGroupsExpanded(state.groupExpansion, run, state.tab, groups, true);
      rerenderMainPreservingFocus('[data-testid="expand-all"]');
      return;
    }

    const collapseAllBtn = e.target.closest('[data-action="collapse-all"]');
    if (collapseAllBtn && run) {
      const groups = buildCaseGroups(run.cases);
      setAllGroupsExpanded(state.groupExpansion, run, state.tab, groups, false);
      rerenderMainPreservingFocus('[data-testid="collapse-all"]');
      return;
    }

    // Duplicate failure cluster toggle
    const clusterBtn = e.target.closest('[data-cluster-toggle]');
    if (clusterBtn && run) {
      const clusterKey = clusterBtn.getAttribute('data-cluster-toggle');
      const stateKey = `${runScopeKey(run)}:${clusterKey}`;
      const currentlyExpanded = clusterBtn.getAttribute('aria-expanded') === 'true';
      state.clusterExpansion.set(stateKey, !currentlyExpanded);
      rerenderMainPreservingFocus(`[data-cluster-toggle="${CSS.escape(clusterKey)}"]`);
      return;
    }

    // Primary Reproduce button (row/evidence level — must stop propagation!)
    const reproBtn = e.target.closest('[data-action="reproduce-case"]');
    if (reproBtn && run) {
      e.stopPropagation();
      const id = reproBtn.getAttribute('data-case-id');
      const item = run.cases.find((c) => c.id === id);
      if (item) openDetail(item, { autoReproduce: true });
      return;
    }

    // Secondary copy error
    const copyErrBtn = e.target.closest('[data-action="copy-error"]');
    if (copyErrBtn && run) {
      e.stopPropagation();
      const id = copyErrBtn.getAttribute('data-case-id');
      const item = run.cases.find((c) => c.id === id);
      if (item && item.error) {
        await copyToClipboard(`${run.ticket} ${item.id} (${item.name}): ${item.error}`);
        showToast(`Copied error for ${item.id}`);
      }
      return;
    }

    // Secondary view case
    const viewBtn = e.target.closest('[data-action="view-case"]');
    if (viewBtn && run) {
      e.stopPropagation();
      const id = viewBtn.getAttribute('data-case-id');
      const item = run.cases.find((c) => c.id === id);
      if (item) openDetail(item, { autoReproduce: false });
      return;
    }

    // Evidence checkbox
    const check = e.target.closest('[data-action="toggle-check"]');
    if (check) {
      e.stopPropagation();
      const id = check.getAttribute('data-case-id');
      if (check.checked) state.checkedCases.add(id);
      else state.checkedCases.delete(id);
      rerenderMainPreservingFocus(null);
      return;
    }

    // Evidence bulk delete request (selected items only)
    const delBulk = e.target.closest('[data-action="request-delete-bulk"]');
    if (delBulk && run) {
      const selected = [...state.checkedCases].filter((id) => {
        const item = run.cases.find((c) => c.id === id);
        return item && hasArtifact(item);
      });
      if (selected.length > 0) {
        state.pendingDeleteIds = selected;
        rerenderMainPreservingFocus(null);
      }
      return;
    }

    if (e.target.closest('[data-action="cancel-delete"]')) {
      state.pendingDeleteIds = null;
      rerenderMainPreservingFocus(null);
      return;
    }

    if (e.target.closest('[data-action="confirm-delete"]') && run && state.pendingDeleteIds) {
      const ids = state.pendingDeleteIds;
      for (const id of ids) {
        const item = run.cases.find((c) => c.id === id);
        if (item) item.deleted = true;
        state.checkedCases.delete(id);
      }
      state.pendingDeleteIds = null;
      renderShell();
      if (state.detailOpen && state.detailMode === 'case' && ids.includes(state.selectedCaseId)) {
        const cur = run.cases.find((c) => c.id === state.selectedCaseId);
        if (cur) openDetail(cur, { autoReproduce: false, syncHash: false });
      }
      showToast(`Deleted evidence files for ${ids.join(', ')} (history preserved)`);
      return;
    }

    if (e.target.closest('[data-action="export-selected"]') && run) {
      const selectedCases = run.cases.filter((c) => state.checkedCases.has(c.id));
      exportRunCasesHtml(run, selectedCases, true);
      return;
    }

    // Stage toggle
    const stageBtn = e.target.closest('[data-stage-id]');
    if (stageBtn) {
      const id = stageBtn.getAttribute('data-stage-id');
      state.selectedStageId = state.selectedStageId === id ? null : id;
      rerenderMainPreservingFocus(`[data-stage-id="${id}"]`);
      return;
    }

    if (e.target.closest('[data-action="export-report"]') && run) {
      exportRunCasesHtml(run, run.cases, false);
      return;
    }

    if (e.target.closest('[data-action="close-stage"]')) {
      state.selectedStageId = null;
      rerenderMainPreservingFocus(null);
      return;
    }

    // Pipeline status filter chips
    const filterBtn = e.target.closest('[data-filter]');
    if (filterBtn) {
      state.filter = filterBtn.getAttribute('data-filter') || 'all';
      const tid = filterBtn.getAttribute('data-testid');
      rerenderMainPreservingFocus(tid ? `[data-testid="${tid}"]` : null);
      return;
    }

    // Evidence filter chips
    const evFilterBtn = e.target.closest('[data-ev-filter]');
    if (evFilterBtn && run) {
      const nextFilter = evFilterBtn.getAttribute('data-ev-filter') || 'all';
      const tid = evFilterBtn.getAttribute('data-testid');
      setEvidenceFilter(run, nextFilter);
      if (nextFilter === 'media') {
        const mediaGroups = buildCaseGroups(run.cases.filter((c) => hasArtifact(c)));
        setAllGroupsExpanded(state.groupExpansion, run, 'evidence', mediaGroups, true);
      }
      rerenderMainPreservingFocus(tid ? `[data-testid="${tid}"]` : null);
      return;
    }

    if (e.target.closest('[data-action="reset-filters"]')) {
      state.filter = 'all';
      state.caseQuery = '';
      rerenderMainPreservingFocus(null);
      return;
    }

    if (e.target.closest('[data-action="reset-ev-filter"]') && run) {
      setEvidenceFilter(run, 'all');
      state.caseQuery = '';
      rerenderMainPreservingFocus(null);
      return;
    }

    // Empty workspace & waiting actions
    if (e.target.closest('[data-action="copy-sample-prompt"]')) {
      await copyToClipboard(SAMPLE_PROMPT);
      showToast('Sample prompt copied');
      return;
    }

    if (e.target.closest('[data-action="copy-agent-resume"]') && run) {
      await copyToClipboard(`Resume CaseSnap run ${run.id} for ticket ${run.ticket} on ${run.url} and report pending test results.`);
      showToast(`Copied resume prompt for ${run.ticket}`);
      return;
    }

    if (e.target.closest('[data-action="load-sample-run"]')) {
      go('#AUTH-123/pipeline');
      return;
    }

    // Row click (Pipeline group row or Evidence list row)
    const row = e.target.closest('[data-case-id]');
    if (row && run) {
      const id = row.getAttribute('data-case-id');
      const item = run.cases.find((c) => c.id === id);
      if (item) openDetail(item, { autoReproduce: false });
    }
  });

  // Inline case search input (works across collapsed groups, preserves focus)
  els.mainContent.addEventListener('input', (e) => {
    if (e.target && e.target.id === 'case-search') {
      const pos = e.target.selectionStart;
      state.caseQuery = e.target.value;
      const savedScroll = els.mainContent ? els.mainContent.scrollTop : 0;
      renderMainContent();
      if (els.mainContent) els.mainContent.scrollTop = savedScroll;
      const nextInput = document.getElementById('case-search');
      if (nextInput) {
        nextInput.focus({ preventScroll: true });
        try {
          nextInput.setSelectionRange(pos, pos);
        } catch (_) {}
      }
    }
  });

  // Keyboard activation on case rows
  els.mainContent.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter' && e.key !== ' ') return;
    if (e.target.matches('button, input, select, a')) return;
    const row = e.target.closest('[data-case-id]');
    const run = getActiveRun();
    if (row && run) {
      e.preventDefault();
      const item = run.cases.find((c) => c.id === row.getAttribute('data-case-id'));
      if (item) openDetail(item, { autoReproduce: false });
    }
  });

  // Global keyboard shortcut (Escape closes drawer/detail)
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      const openModal = document.querySelector('dialog[open]');
      if (openModal || (e.target instanceof Element && e.target.closest('dialog'))) return;
      if (state.drawerOpen) {
        closeMobileDrawer();
        return;
      }
      if (state.detailOpen) {
        closeDetail({ userInitiated: true });
      }
    }
  });

  window.addEventListener('hashchange', () => {
    if (state.suppressHash) return;
    applyHashRoute(window.location.hash);
  });

  window.addEventListener('popstate', () => {
    if (state.suppressHash) return;
    applyHashRoute(window.location.hash);
  });

  window.addEventListener('resize', () => {
    if (!isMobileViewport() && state.drawerOpen) closeMobileDrawer();
  });
}

/* ==========================================================================
   Bootstrap
   ========================================================================== */

function populateStaticIcons() {
  $('brand-mark').innerHTML = icon('casesnap', 15);
  $('project-chevron').innerHTML = icon('chevrons-up-down', 13);
  $('settings-icon').innerHTML = icon('settings', 15);
  $('btn-sidebar-toggle').innerHTML = icon('panel-left', 16);
  $('tab-pipeline-icon').innerHTML = icon('workflow', 14);
  $('tab-evidence-icon').innerHTML = icon('image', 14);
}

function init() {
  els.appShell = $('app-shell');
  els.sidebarBackdrop = $('sidebar-backdrop');
  els.projectSelect = $('project-select');
  els.sidebarRuns = $('sidebar-runs');
  els.btnSettings = $('btn-settings');
  els.btnSidebarToggle = $('btn-sidebar-toggle');
  els.topbarBreadcrumb = $('topbar-breadcrumb');
  els.subbar = $('subbar');
  els.navPipeline = $('nav-pipeline');
  els.navEvidence = $('nav-evidence');
  els.tabPipelineCount = $('tab-pipeline-count');
  els.tabEvidenceCount = $('tab-evidence-count');
  els.envMeta = $('env-meta');
  els.mainContent = $('main-content');
  els.activityBar = $('activity-bar');
  els.detailResizer = $('detail-resizer');
  els.detailPanel = $('detail-panel');
  els.toastHost = $('toast-host');

  populateStaticIcons();
  applyTheme('light');
  setupDetailResizer();
  bindEvents();
  applyHashRoute(window.location.hash);
}

if (document.readyState === 'loading') {
  document.addEventListener('DOMContentLoaded', init);
} else {
  init();
}
