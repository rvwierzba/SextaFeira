import React from 'react';

export interface ApprovalInfo { action: string; details: { label: string; value: string }[]; choices?: string[] | null; question?: string | null; }

/** Tudo o que será feito, por inteiro: a voz resume, aqui nada é cortado. */
export const ApprovalCard: React.FC<{ request: ApprovalInfo; onAnswer: (answer: string) => void }> = ({ request, onAnswer }) => (
  <section className="hud-panel hud-setup-card" role="alertdialog" aria-labelledby="approval-title">
    <h2 id="approval-title">{request.question ?? `Posso ${request.action}?`}</h2>
    {request.details.length > 0 && (
      <dl className="hud-approval-details">
        {request.details.map(d => <React.Fragment key={d.label}><dt>{d.label}</dt><dd>{d.value}</dd></React.Fragment>)}
      </dl>
    )}
    <div className="hud-approval-actions">
      {request.choices?.map(c => <button key={c} type="button" onClick={() => onAnswer(c)}>{c}</button>)}
      <button type="button" className="hud-approval-no" onClick={() => onAnswer('Não')}>{request.choices ? 'Nenhum' : 'Não'}</button>
      {!request.choices && <button type="button" onClick={() => onAnswer('Sim')}>Sim, pode</button>}
    </div>
  </section>
);
