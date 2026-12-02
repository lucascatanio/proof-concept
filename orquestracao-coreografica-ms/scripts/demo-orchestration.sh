#!/usr/bin/env bash
# Demonstra os 3 cenários na saga ORQUESTRADA. Requer apenas bash + curl.
# Uso: ./scripts/demo-orchestration.sh [sucesso|falha-pagamento|falha-nf|nf-esgotada|todos]
set -euo pipefail

ORCH=${ORCH:-http://localhost:5100}
INVENTORY=${INVENTORY:-http://localhost:5102}
PAYMENT=${PAYMENT:-http://localhost:5103}
INVOICE=${INVOICE:-http://localhost:5104}
TIMEOUT=${TIMEOUT:-120}

json_field() { grep -o "\"$1\":\"[^\"]*\"" | head -1 | cut -d'"' -f4; }
title() { printf '\n\033[1;36m══════ %s ══════\033[0m\n' "$*"; }

checkout() { # $1=cardToken $2=sku $3=qty $4=amount
  curl -sf -X POST "$ORCH/checkout" -H 'Content-Type: application/json' \
    -d "{\"customerId\":\"cliente-42\",\"email\":\"cliente42@example.com\",\"sku\":\"$2\",\"quantity\":$3,\"amount\":$4,\"cardToken\":\"$1\"}"
}

wait_saga() { # espera status terminal e imprime a timeline
  local id=$1 start=$SECONDS body status
  while :; do
    body=$(curl -sf "$ORCH/sagas/$id")
    status=$(echo "$body" | json_field status)
    case $status in Completed|Compensated|RequiresManualIntervention) break;; esac
    (( SECONDS - start > TIMEOUT )) && { echo "timeout aguardando saga ($status)"; break; }
    sleep 1
  done
  echo "Status final: $status"
  echo "Timeline:"
  echo "$body" | grep -o '"message":"[^"]*"' | cut -d'"' -f4 | sed 's/^/  • /'
}

sucesso() {
  title "1) COMPRA COM SUCESSO (PS5)"
  local r id; r=$(checkout tok_visa PS5 1 4499.90); echo "$r"
  id=$(echo "$r" | json_field sagaId)
  wait_saga "$id"
  echo; echo "Estoque:"; curl -s "$INVENTORY/stock"; echo
}

falha_pagamento() {
  title "2) FALHA NO PAGAMENTO => COMPENSAÇÃO (repor estoque -> cancelar pedido)"
  local r id order; r=$(checkout tok_declined PS5 2 8999.80); echo "$r"
  id=$(echo "$r" | json_field sagaId); order=$(echo "$r" | json_field orderId)
  wait_saga "$id"
  echo; echo "Reserva (deve estar Released):"; curl -s "$INVENTORY/reservations/$order"; echo
}

falha_nf() {
  title "3) FALHA NA NF APÓS PAGAMENTO APROVADO => RETRY (sem estorno)"
  echo "Prefeitura vai falhar as próximas 3 chamadas:"
  curl -s -X POST "$INVOICE/chaos/prefeitura" -H 'Content-Type: application/json' -d '{"failNext":3}'; echo
  local r id order; r=$(checkout tok_visa PS5 1 4499.90); echo "$r"
  id=$(echo "$r" | json_field sagaId); order=$(echo "$r" | json_field orderId)
  wait_saga "$id"
  echo; echo "Tentativas de emissão:"; curl -s "$INVOICE/invoices/$order"; echo
  echo "Pagamento (continua Approved):"; curl -s "$PAYMENT/payments/$order"; echo
}

nf_esgotada() {
  title "4) (extra) PREFEITURA FORA DO AR => tentativas esgotadas => intervenção manual"
  curl -s -X POST "$INVOICE/chaos/prefeitura" -H 'Content-Type: application/json' -d '{"outage":true}'; echo
  local r id; r=$(checkout tok_visa PS5 1 4499.90); echo "$r"
  id=$(echo "$r" | json_field sagaId)
  wait_saga "$id"
  echo; echo "Prefeitura voltou; operador retoma a saga:"
  curl -s -X DELETE "$INVOICE/chaos/prefeitura"; echo
  curl -s -X POST "$ORCH/sagas/$id/resume"; echo
  wait_saga "$id"
}

case "${1:-todos}" in
  sucesso) sucesso ;;
  falha-pagamento) falha_pagamento ;;
  falha-nf) falha_nf ;;
  nf-esgotada) nf_esgotada ;;
  todos) sucesso; falha_pagamento; falha_nf ;;
  *) echo "uso: $0 [sucesso|falha-pagamento|falha-nf|nf-esgotada|todos]"; exit 1 ;;
esac
