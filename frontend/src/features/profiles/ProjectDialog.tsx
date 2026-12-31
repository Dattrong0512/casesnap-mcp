import { useEffect, useRef, useState } from 'react';
import { Plus, X } from 'lucide-react';
import { api } from '../../lib/api';
import type { Project, ProjectList } from '../../lib/types';

interface Props {
  project?: Project;
  existing: string[];
  onSave: (projects: ProjectList) => void;
  onClose: () => void;
}

export function ProjectDialog({ project, existing, onSave, onClose }: Props) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [name, setName] = useState(project?.projectId ?? '');
  const [urls, setUrls] = useState(project?.urls.length ? project.urls : ['']);
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);

  useEffect(() => { dialog.current?.showModal(); }, []);

  async function save(event: React.FormEvent) {
    event.preventDefault();
    const projectId = name.trim();
    if (!project && existing.some(id => id.toLowerCase() === projectId.toLowerCase())) {
      setError('This project already exists. Select it in the sidebar.');
      return;
    }
    const targets = urls.map(url => url.trim()).filter(Boolean);
    const activeUrl = targets.find(u => u === project?.activeUrl) ?? targets[0] ?? null;
    setSaving(true);
    setError('');
    try {
      onSave(await api.saveProject({ projectId, urls: targets, activeUrl }));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not save project.');
      setSaving(false);
    }
  }

  return (
    <dialog className="live-dialog project-dialog" ref={dialog} aria-labelledby="project-title" onCancel={onClose}>
      <form onSubmit={save}>
        <header className="live-dialog-head">
          <h2 id="project-title">{project ? 'Project URLs' : 'New project'}</h2>
          <button type="button" className="icon-btn" aria-label="Close" onClick={onClose}><X size={16} /></button>
        </header>
        <div className="live-dialog-body">
          <label className="live-field">
            Project name
            <input className="live-input" required maxLength={64} value={name} readOnly={!!project}
              placeholder="my-project" onChange={e => setName(e.target.value)} />
          </label>
          <div className="live-field">
            Project URLs
            {urls.map((value, i) => (
              <div className="project-row" key={i}>
                <input type="url" aria-label={`Project URL ${i + 1}`} className="live-input mono" value={value}
                  placeholder="https://localhost:44333" onChange={e => setUrls(urls.map((u, j) => i === j ? e.target.value : u))} />
                <button type="button" className="icon-btn" aria-label={`Remove URL ${i + 1}`}
                  onClick={() => setUrls(urls.filter((_, j) => j !== i))}><X size={15} /></button>
              </div>
            ))}
          </div>
          <button type="button" className="live-btn" onClick={() => setUrls([...urls, ''])}><Plus size={14} /> Add URL</button>
          {error && <p role="alert" className="live-dialog-error">{error}</p>}
        </div>
        <footer className="live-dialog-foot">
          <button type="submit" disabled={saving} className="live-btn live-btn-primary">{project ? 'Save URLs' : 'Create project'}</button>
        </footer>
      </form>
    </dialog>
  );
}
