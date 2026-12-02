#!/usr/bin/env bash
# Demonstra os 3 cenários na saga COREOGRAFADA. Requer apenas bash + curl.
# Uso: ./scripts/demo-choreography.sh [sucesso|falha-pagamento|falha-nf|todos]
set -euo pipefail

ORDER=${ORDER:-http://localhost:5201}
INVENTORY=${INVENTORY:-http://localhost:5202}
PAYMENT=${PAYMENT:-http://localhost:5203}
INVOICE=${INVOICE:-http://localhost:5204}
NOTIFICATION=${NOTIFICATION:-http://localhost:5205}
TIMEOUT=${TIMEOUT:-120}

json_field() { grep -o "\"$1\":\"[^\"]*\"" | head -1 | cut -d'"' -f4; }
title() { printf '\n\033[1;35m══════ %s ══════\033[0m\n' "$*"; }

place_order() { # $1=cardToken $2=sku $3=qty $4=amount
  curl -sf -X POST "$ORDER/orders" -H 'Content-Type: application/json' \
    -d "{\"customerId\":\"cliente-42\",\"email\":\"cliente42@example.com\",\"sku\":\"$2\",\"quantity\":$3,\"amount\":$4,\"cardToken\":\"$1\"}"
}

# Sem orquestrador não existe "status da saga": o melhor que temos é o status do pedido
# + consultar cada serviço para reconstruir o que aconteceu (ver trace()).
wait_order() { # $1=orderId $2=status esperado (Completed|Cancelled)
  local id=$1 expected=$2 start=$SECONDS status
  while :; do
    status=$(curl -sf "$ORDER/orders/$id" | json_field status)
    [[ $status == "$expected" ]] && break
    (( SECONDS - start > TIMEOUT )) && { echo "timeout aguardando pedido ($status)"; break; }
    sleep 1
  done
  echo "Status do pedido: $status"
}

trace() { # rastreamento distribuído "na mão": cada serviço tem uma parte da história
  local id=$1
  echo "── rastreio do pedido $id em cada serviço ──"
  echo -n "  order:        "; curl -s "$ORDER/orders/$id"; echo
  echo -n "  inventory:    "; curl -s "$INVENTORY/reservations/$id"; echo
  echo -n "  payment:      "; curl -s "$PAYMENT/payments/$id"; echo
  echo -n "  invoice:      "; curl -s "$INVOICE/invoices/$id"; echo
  sleep 1
  echo -n "  notification: "; curl -s "$NOTIFICATION/notifications?orderId=$id"; echo
}

sucesso() {
  title "1) COMPRA COM SUCESSO (PS5)"
  local r id; r=$(place_order tok_visa PS5 1 4499.90); echo "$r"
  id=$(echo "$r" | json_field orderId)
  wait_order "$id" Completed; trace "$id"
}

falha_pagamento() {
  title "2) FALHA NO PAGAMENTO => COMPENSAÇÃO (Inventory repõe estoque, Order cancela)"
  local r id; r=$(place_order tok_declined PS5 2 8999.80); echo "$r"
  id=$(echo "$r" | json_field orderId)
  wait_order "$id" Cancelled; sleep 1; trace "$id"
  echo; echo "Estoque:"; curl -s "$INVENTORY/stock"; echo
}

falha_nf() {
  title "3) FALHA NA NF APÓS PAGAMENTO APROVADO => RETRY VIA BROKER (sem estorno)"
  curl -s -X POST "$INVOICE/chaos/prefeitura" -H 'Content-Type: application/json' -d '{"failNext":3}'; echo
  local r id; r=$(place_order tok_visa PS5 1 4499.90); echo "$r"
  id=$(echo "$r" | json_field orderId)
  echo "(retry a cada 3s pela fila chor.invoice-service.retry; acompanhe com: docker compose logs -f chor-invoice)"
  wait_order "$id" Completed; trace "$id"
}

case "${1:-todos}" in
  sucesso) sucesso ;;
  falha-pagamento) falha_pagamento ;;
  falha-nf) falha_nf ;;
  todos) sucesso; falha_pagamento; falha_nf ;;
  *) echo "uso: $0 [sucesso|falha-pagamento|falha-nf|todos]"; exit 1 ;;
esac
