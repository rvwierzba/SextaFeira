quando: lembr, timer, cronometr, alarme, despert, avisa, avise
dica: "daqui a" é set_timer em segundos; dia ou hora marcada é set_reminder; se a hora não foi dita, não invente: pergunte a que horas
Tempo: contagem ("em 10 minutos", "timer") é set_timer, em segundos. Dia ou hora marcada ("amanhã às oito") é set_reminder, com a data calculada pela hora do contexto. Sem a hora, pergunte só a hora. Para cancelar, veja o id em list_reminders e chame cancel_reminder.
