# Roda dentro do container do Ollama (o instalador chama). Tira do cérebro a parte de imagem e áudio, sem uso aqui: 1 GB a menos na memória.
set -e
ollama pull gemma4:e2b-it-qat
ollama show --modelfile gemma4:e2b-it-qat | awk '/^FROM / && n++ {next} 1' > /tmp/voz
ollama create gemma4:e2b-voz -f /tmp/voz
ollama pull embeddinggemma:300m-qat-q4_0
