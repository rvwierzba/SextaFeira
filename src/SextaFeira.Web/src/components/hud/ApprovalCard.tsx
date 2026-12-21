import React from 'react';

export interface ApprovalInfo { action: string; details: { label: string; value: string }[]; }

/** Tudo o que será feito, por inteiro: a voz resume, aqui nada é cortado. */
export const ApprovalCard: React.FC<{ request: ApprovalInfo; onAnswer: (yes: boolean) => void }> = ({ request, onAnswer }) => (
  <section className="hud-panel hud-setup-card" role="alertdialog" aria-labelledby="approval-title">
    <h2 id="approval-title">Posso {request.action}?</h2>
    {request.details.length > 0 && (
      <dl className="hud-approval-details">
        {request.details.map(d => <React.Fragment key={d.label}><dt>{d.label}</dt><dd>{d.value}</dd></React.Fragment>)}
      </dl>
    )}
    <div className="hud-approval-actions">
      <button type="button" className="hud-approval-no" onClick={() => onAnswer(false)}>Não</button>
      <button type="button" onClick={() => onAnswer(true)}>Sim, pode</button>
    </div>
  </section>
);
