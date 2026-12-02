# Saga Pattern PoC: Orquestração vs. Coreografia (.NET 10 + RabbitMQ + PostgreSQL)

Prova de conceito de um checkout de e-commerce (compra de um PS5) implementado duas vezes no mesmo monorepo, com os mesmos 5 microsserviços, para comparar os dois estilos de Saga lado a lado:

| | Módulo A: [`/orchestration`](orchestration) | Módulo B: [`/choreography`](choreography) |
|---|---|---|
| Coordenação | `CheckoutOrchestrator` central com máquina de estados persistida | Nenhuma: cada serviço reage a eventos de domínio |
| Mensagens | Comandos (`orchestration.commands`) + respostas (`orchestration.replies`) | Eventos (`choreography.events`) |
| Dual write | Outbox no orquestrador + reenvio por timeout + idempotência nos serviços | Transactional Outbox + Inbox em todos os serviços que publicam |
| Retry pós-pivô | Política central (backoff exponencial, intervenção manual) | Política no consumidor (fila de retry com TTL, DLQ, redrive) |

Stack: C# / .NET 10 (LTS), ASP.NET Core Minimal APIs, EF Core 10 + Npgsql, RabbitMQ.Client 7 (publisher confirms), PostgreSQL 17, RabbitMQ 4, xUnit. Tudo sobe com um único `docker-compose.yml`.

## Sumário

1. [Estrutura do repositório](#1-estrutura-do-repositório)
2. [Domínio e serviços](#2-domínio-e-serviços)
3. [Módulo A: Orquestração](#3-módulo-a-saga-orquestrada)
4. [Módulo B: Coreografia](#4-módulo-b-saga-coreografada)
5. [Comparação dos fluxos](#5-comparação-direta-dos-fluxos)
6. [Tabela de trade-offs](#6-tabela-de-trade-offs)
7. [Como executar](#7-como-executar)
8. [Simulando os cenários](#8-simulando-os-cenários)
9. [Experimentos de resiliência](#9-experimentos-de-resiliência)
10. [Testes automatizados](#10-testes-automatizados)
11. [Decisões e simplificações](#11-decisões-de-projeto-e-simplificações-da-poc)
12. [Troubleshooting](#12-troubleshooting)

## 1. Estrutura do repositório

```
.
├── docker-compose.yml              # infra + os 11 serviços (perfis: orchestration | choreography | all)
├── Dockerfile                      # uma imagem com todos os serviços publicados em /app/<Projeto>
├── SagaPoC.slnx
├── shared/
│   └── SagaPoC.BuildingBlocks/     # infraestrutura genérica (nenhuma regra de negócio):
│       ├── Messaging/              #   RabbitMQ: publisher com confirms, consumidor com retry/DLQ, redrive da DLQ
│       ├── Outbox/                 #   Transactional Outbox + Inbox (EF Core), worker de publicação
│       ├── Hosting/                #   defaults, connection string, criação de banco, paginação
│       └── Simulation/             #   "chaos switch" para simular falhas de dependências externas
├── orchestration/
│   ├── src/
│   │   ├── Orchestration.Contracts/        # comandos e respostas
│   │   ├── Orchestration.Orchestrator/     # CheckoutOrchestrator (máquina de estados + banco próprio)
│   │   ├── Orchestration.OrderService/
│   │   ├── Orchestration.InventoryService/
│   │   ├── Orchestration.PaymentService/
│   │   ├── Orchestration.InvoiceService/
│   │   └── Orchestration.NotificationService/
│   └── tests/Orchestration.Tests/
├── choreography/
│   ├── src/
│   │   ├── Choreography.Contracts/         # eventos de domínio
│   │   ├── Choreography.OrderService/      # entrada da saga (POST /orders)
│   │   ├── Choreography.InventoryService/
│   │   ├── Choreography.PaymentService/
│   │   ├── Choreography.InvoiceService/
│   │   └── Choreography.NotificationService/
│   └── tests/Choreography.Tests/
├── requests/                       # orchestration.http, choreography.http
└── scripts/                        # demo-orchestration.sh, demo-choreography.sh (bash + curl)
```

Cada serviço segue a mesma organização interna:

```
<Servico>/
├── Domain/          # entidades com comportamento (ex.: Product.Reserve/Release, Order.Cancel) e ports (IPaymentGateway, IEmailSender...)
├── Application/     # casos de uso de entrada HTTP (quando existem: PlaceOrder, StartCheckout, ResumeSaga)
├── Handlers/        # um handler por mensagem consumida (Inbox + regra de domínio + Outbox/resposta)
├── Persistence/     # DbContext e seed
├── Infrastructure/  # implementações simuladas dos ports (FakeCardGateway, SimulatedEmailSender...)
└── Program.cs       # composition root: registra dependências e endpoints
```

Os dois módulos não compartilham código de domínio. A regra de negócio de cada serviço está duplicada de propósito para que a comparação seja justa. Apenas a infraestrutura técnica (cliente RabbitMQ, Outbox) fica em `shared/`.

## 2. Domínio e serviços

| Serviço | Responsabilidade | Tipo de transação na saga | Orquestração | Coreografia | Banco |
|---|---|---|---|---|---|
| `CheckoutOrchestrator` | Coordena a saga, persiste o estado | n/a | `:5100` | n/a | `orch_saga` |
| `OrderService` | Criar / cancelar pedido | Compensável | `:5101` | `:5201` | `orch_order` / `chor_order` |
| `InventoryService` | Reservar / repor estoque (PS5 = 10 un.) | Compensável | `:5102` | `:5202` | `orch_inventory` / `chor_inventory` |
| `PaymentService` | Cobrar o cartão | Pivô (ponto de não retorno) | `:5103` | `:5203` | `orch_payment` / `chor_payment` |
| `InvoiceService` | Emitir NFS-e na "prefeitura" | Retentável | `:5104` | `:5204` | `orch_invoice` / `chor_invoice` |
| `NotificationService` | Avisar o cliente | Retentável | `:5105` | `:5205` | `orch_notification` / `chor_notification` |

Cada serviço tem o próprio banco PostgreSQL (database per service) e só conhece a sua connection string. São 11 bancos num único servidor, para a PoC ficar leve.

Dados de teste:

| Produto (`sku`) | Estoque inicial |
|---|---|
| `PS5` | 10 |
| `XBOX-SX` | 5 |
| `SWITCH-2` | 0 (para simular falta de estoque) |

| `cardToken` | Resultado |
|---|---|
| `tok_visa` (padrão) | Aprovado |
| `tok_declined` | Recusado pela operadora |
| `tok_insufficient_funds` | Saldo insuficiente |
| qualquer token com `amount > 20000` | Acima do limite |

Para simular falhas externas há o `ChaosSwitch`: `POST /chaos/prefeitura` no InvoiceService e `POST /chaos/email` no NotificationService, com `{"failNext": N}` para falhar as próximas N chamadas ou `{"outage": true}` para indisponibilidade contínua. `DELETE` normaliza.

### Classificação das transações

```mermaid
flowchart LR
    subgraph C["Compensáveis (podem ser desfeitas)"]
        direction LR
        A["1. Criar Pedido<br/><i>comp.: Cancelar Pedido</i>"] --> B["2. Reservar Estoque<br/><i>comp.: Repor Estoque</i>"]
    end
    subgraph P["Pivô (go / no-go)"]
        PG["3. Cobrar Pagamento"]
    end
    subgraph R["Retentáveis (só andam para frente)"]
        direction LR
        NF["4. Emitir NF"] --> NT["5. Notificar Cliente"]
    end
    B --> PG
    PG -- aprovado --> NF
    PG -. recusado: compensa 2 e depois 1 .-> B
    style P fill:#ffe5b4,stroke:#d48a00
    style C fill:#e3f2fd,stroke:#1e88e5
    style R fill:#e8f5e9,stroke:#43a047
```

* Antes do pivô, qualquer falha dispara as compensações dos passos já concluídos, em ordem reversa.
* Depois do pivô (pagamento aprovado) não existe compensação. NF e notificação são re-tentadas até dar certo. Se as tentativas acabarem, a saga para em `RequiresManualIntervention`, mas o pagamento nunca é estornado automaticamente.

## 3. Módulo A: Saga orquestrada

### Arquitetura

```mermaid
flowchart TB
    Client(["Cliente HTTP"]) -->|POST /checkout| ORC
    subgraph ORC["CheckoutOrchestrator"]
        SM["CheckoutSagaStateMachine<br/>(pura, sem I/O)"]
        SCH["SagaSchedulerService<br/>retry com backoff + timeout"]
        OBX["Outbox worker"]
    end
    ORC <--> SDB[("orch_saga<br/>Sagas, SagaLog,<br/>OutboxMessages, InboxMessages")]
    OBX -->|comandos| CMD{{"exchange<br/>orchestration.commands"}}
    CMD --> OS["OrderService"] & IS["InventoryService"] & PS["PaymentService"] & NS["InvoiceService"] & NTS["NotificationService"]
    OS & IS & PS & NS & NTS -->|respostas| REP{{"exchange<br/>orchestration.replies"}}
    REP --> ORC
    OS --- ODB[("orch_order")]
    IS --- IDB[("orch_inventory")]
    PS --- PDB[("orch_payment")]
    NS --- NDB[("orch_invoice")]
    NTS --- NTDB[("orch_notification")]
```

### Onde está cada conceito no código

| Conceito | Arquivo |
|---|---|
| Classificação explícita das etapas (`Compensable` / `Pivot` / `Retryable` / `Compensation`), ordem, compensações e comando de cada passo (fonte única) | [`Saga/CheckoutSagaDefinition.cs`](orchestration/src/Orchestration.Orchestrator/Saga/CheckoutSagaDefinition.cs) |
| Máquina de estados (transições, compensação reversa, retry, timeout) | [`Saga/CheckoutSagaStateMachine.cs`](orchestration/src/Orchestration.Orchestrator/Saga/CheckoutSagaStateMachine.cs) |
| Estado persistido da saga | [`Saga/CheckoutSaga.cs`](orchestration/src/Orchestration.Orchestrator/Saga/CheckoutSaga.cs) |
| Tratamento atômico de respostas (estado + outbox + inbox num único commit) | [`Messaging/SagaReplyHandler.cs`](orchestration/src/Orchestration.Orchestrator/Messaging/SagaReplyHandler.cs) |
| Retries agendados e reenvio por timeout (recuperação) | [`Messaging/SagaSchedulerService.cs`](orchestration/src/Orchestration.Orchestrator/Messaging/SagaSchedulerService.cs) |
| Gravação de uma transição (comandos no Outbox + token de concorrência), usada por todos os pontos que avançam a saga | `SagaDbContext.RecordTransition()` em [`Persistence/SagaDbContext.cs`](orchestration/src/Orchestration.Orchestrator/Persistence/SagaDbContext.cs) |
| Casos de uso HTTP (iniciar checkout, retomar saga) | [`Application/`](orchestration/src/Orchestration.Orchestrator/Application) e [`Api/CheckoutEndpoints.cs`](orchestration/src/Orchestration.Orchestrator/Api/CheckoutEndpoints.cs) |
| Garantia "nunca compensar após o pivô" | `FailAndCompensate()` lança exceção se `PivotPassed == true` |

### Máquina de estados

```mermaid
stateDiagram-v2
    direction LR
    [*] --> CreateOrder
    CreateOrder --> ReserveStock: OrderCreated
    ReserveStock --> ProcessPayment: StockReserved
    ReserveStock --> CompensateCancelOrder: StockOutOfStock
    ProcessPayment --> IssueInvoice: PaymentApproved (PIVÔ)
    ProcessPayment --> CompensateReleaseStock: PaymentFailed
    CompensateReleaseStock --> CompensateCancelOrder: StockReleased
    CompensateCancelOrder --> NotifyCustomer: OrderCancelled
    IssueInvoice --> IssueInvoice: InvoiceFailed (retry com backoff)
    IssueInvoice --> NotifyCustomer: InvoiceIssued
    IssueInvoice --> ManualIntervention: tentativas esgotadas
    NotifyCustomer --> NotifyCustomer: NotificationFailed (retry)
    NotifyCustomer --> Completed: NotificationSent (pós-pivô)
    NotifyCustomer --> Compensated: NotificationSent (após compensar)
    ManualIntervention --> IssueInvoice: POST /sagas/{id}/resume
    Completed --> [*]
    Compensated --> [*]
```

### Fluxo feliz (orquestração)

```mermaid
sequenceDiagram
    autonumber
    actor C as Cliente
    participant O as CheckoutOrchestrator
    participant Ord as OrderService
    participant Inv as InventoryService
    participant Pay as PaymentService
    participant NF as InvoiceService
    participant Not as NotificationService
    C->>O: POST /checkout
    O->>O: grava Saga + CreateOrder no Outbox (1 transação)
    O-->>C: 202 Accepted (sagaId)
    O->>Ord: CreateOrder
    Ord-->>O: OrderCreated
    O->>Inv: ReserveStock
    Inv-->>O: StockReserved
    O->>Pay: ProcessPayment
    Pay-->>O: PaymentApproved
    Note over O: PIVÔ ultrapassado. Daqui em diante só anda para frente.
    O->>NF: IssueInvoice
    NF-->>O: InvoiceIssued
    O->>Not: SendNotification (confirmado)
    Not-->>O: NotificationSent
    Note over O: Status = Completed
```

### Falha no pagamento com compensação (orquestração)

```mermaid
sequenceDiagram
    autonumber
    participant O as CheckoutOrchestrator
    participant Ord as OrderService
    participant Inv as InventoryService
    participant Pay as PaymentService
    participant Not as NotificationService
    O->>Ord: CreateOrder
    Ord-->>O: OrderCreated
    O->>Inv: ReserveStock
    Inv-->>O: StockReserved
    O->>Pay: ProcessPayment
    Pay-->>O: PaymentFailed (cartão recusado)
    Note over O: Status = Compensating. Pilha de compensáveis: [CreateOrder, ReserveStock]
    rect rgb(255, 235, 238)
    O->>Inv: ReleaseStock (desfaz o passo 2)
    Inv-->>O: StockReleased
    O->>Ord: CancelOrder (desfaz o passo 1)
    Ord-->>O: OrderCancelled
    end
    O->>Not: SendNotification (cancelado)
    Not-->>O: NotificationSent
    Note over O: Status = Compensated
```

### Falha na NF depois do pagamento aprovado (orquestração)

```mermaid
sequenceDiagram
    autonumber
    participant O as CheckoutOrchestrator
    participant S as SagaScheduler
    participant NF as InvoiceService
    participant Pref as Prefeitura (fake)
    Note over O: Pagamento APROVADO (pivô já passou)
    O->>NF: IssueInvoice (tentativa 1)
    NF->>Pref: emitir
    Pref-->>NF: 503
    NF-->>O: InvoiceFailed
    O->>O: NextRetryAt = agora + 2s (sem compensação)
    S->>O: retry vencido
    O->>NF: IssueInvoice (tentativa 2)
    NF-->>O: InvoiceFailed
    O->>O: NextRetryAt = agora + 4s
    S->>O: retry vencido
    O->>NF: IssueInvoice (tentativa 3)
    NF->>Pref: emitir
    Pref-->>NF: NFSe-2026-123456
    NF-->>O: InvoiceIssued
    Note over O: Segue para NotifyCustomer e termina em Completed
    Note over O,NF: Se esgotar MaxAttempts: RequiresManualIntervention.<br/>O pagamento continua aprovado e o operador retoma com /resume.
```

### Recuperação após queda do orquestrador

* O estado da saga (passo atual, pilha de compensação, tentativas, `NextRetryAt`, `AwaitingReplySince`) fica na tabela `Sagas` do banco `orch_saga`.
* Cada resposta é processada numa única transação: atualiza o estado, grava os próximos comandos no Outbox e registra o `MessageId` no Inbox. Só depois disso a mensagem recebe ACK.
  * Se o processo cair antes do commit, não houve ACK, então o RabbitMQ reentrega a resposta.
  * Se cair depois do commit, os comandos estão no Outbox e o worker os publica quando o processo voltar.
* As respostas que chegam enquanto o orquestrador está fora ficam na fila durável `orch.checkout-orchestrator.replies`.
* Se um serviço cair entre gravar no banco e responder, o `SagaSchedulerService` reenvia o comando após `ReplyTimeout`. Os serviços são idempotentes por `OrderId` (ex.: o `PaymentService` nunca cobra duas vezes o mesmo pedido, por causa do índice único em `Payments.OrderId`).

## 4. Módulo B: Saga coreografada

### Arquitetura e eventos

```mermaid
flowchart LR
    Client(["Cliente HTTP"]) -->|POST /orders| OS
    OS["OrderService"] -- OrderCreated --> EX{{"exchange<br/>choreography.events"}}
    EX -- OrderCreated --> IS["InventoryService"]
    EX -- OrderCreated --> PS["PaymentService"]
    EX -- OrderCreated --> NTS["NotificationService"]
    IS -- "StockReserved / StockOutOfStock / StockReleased" --> EX
    EX -- StockReserved --> PS
    EX -- StockOutOfStock --> OS
    PS -- "PaymentApproved / PaymentFailed" --> EX
    EX -- PaymentApproved --> OS
    EX -- PaymentApproved --> NF["InvoiceService"]
    EX -- PaymentFailed --> OS
    EX -- PaymentFailed --> IS
    OS -- OrderCancelled --> EX
    EX -- OrderCancelled --> NTS
    NF -- InvoiceIssued --> EX
    EX -- InvoiceIssued --> OS
    EX -- InvoiceIssued --> NTS
```

| Evento | Publicado por | Consumido por (reação) |
|---|---|---|
| `OrderCreated` | Order (via Outbox) | Inventory (reserva) · Payment (guarda projeção de cobrança) · Notification (guarda contato) |
| `StockReserved` | Inventory (via Outbox) | Payment (cobra) |
| `StockOutOfStock` | Inventory (via Outbox) | Order (cancela) |
| `PaymentApproved` | Payment (via Outbox) | Order (marca `Paid`) · Invoice (emite NF) |
| `PaymentFailed` | Payment (via Outbox) | Order (cancela) · Inventory (compensa: repõe estoque) |
| `OrderCancelled` | Order (via Outbox) | Notification (avisa cancelamento) |
| `StockReleased` | Inventory (via Outbox) | (auditoria) |
| `InvoiceIssued` | Invoice (via Outbox) | Order (marca `Completed`) · Notification (confirma ao cliente) |

Não existe "estado da saga" em lugar nenhum. O status do pedido no `OrderService` (`Pending → Paid → Completed` ou `Cancelled`) é a melhor aproximação, e o histórico completo precisa ser montado consultando cada serviço (veja a função `trace()` em [`scripts/demo-choreography.sh`](scripts/demo-choreography.sh)).

### Mitigação de dual write: Transactional Outbox e Inbox

O problema: *"salvei o pedido no banco, mas o processo caiu antes de publicar `OrderCreated`"* (ou o contrário). Banco e broker não participam de uma mesma transação.

```mermaid
sequenceDiagram
    autonumber
    participant API as POST /orders
    participant DB as chor_order (PostgreSQL)
    participant W as OutboxPublisherService
    participant MQ as RabbitMQ
    participant INV as InventoryService
    API->>DB: BEGIN
    API->>DB: INSERT Orders (Pending)
    API->>DB: INSERT OutboxMessages (OrderCreated)
    API->>DB: COMMIT (atômico: ambos ou nenhum)
    loop a cada 500ms
        W->>DB: SELECT ... WHERE ProcessedAt IS NULL FOR UPDATE SKIP LOCKED
        W->>MQ: publish (MessageId = OutboxMessages.Id) e aguarda o publisher confirm
        MQ-->>W: ack
        W->>DB: UPDATE ProcessedAt = now()
    end
    MQ->>INV: OrderCreated
    INV->>INV: BEGIN, checa InboxMessages(MessageId), reserva, INSERT Outbox(StockReserved), INSERT Inbox, COMMIT
    INV-->>MQ: ack
```

* Outbox ([`shared/.../Outbox`](shared/SagaPoC.BuildingBlocks/Outbox)): o handler só faz `db.AddToOutbox(...)`, e a mensagem é gravada no mesmo `SaveChanges` da mudança de negócio. O worker publica com publisher confirms e só então marca `ProcessedAt`. Se o broker estiver fora, a mensagem fica pendente (`Attempts` e `LastError` são incrementados) e é publicada quando ele voltar. Isso garante entrega at-least-once.
* Inbox: como pode haver duplicatas, cada consumidor registra `(MessageId, Consumer)` na mesma transação do efeito. Uma reentrega é descartada, o que dá um efeito exactly-once.
* Aplicado em Order e Inventory (conforme o requisito) e também em Payment e Invoice, que publicam eventos críticos (o pivô e a NF). O Notification só consome, então usa apenas o Inbox.

### Fluxo feliz (coreografia)

```mermaid
sequenceDiagram
    autonumber
    actor C as Cliente
    participant Ord as OrderService
    participant MQ as choreography.events
    participant Inv as InventoryService
    participant Pay as PaymentService
    participant NF as InvoiceService
    participant Not as NotificationService
    C->>Ord: POST /orders
    Ord->>Ord: Order(Pending) + Outbox(OrderCreated)
    Ord-->>C: 202 Accepted
    Ord->>MQ: OrderCreated
    MQ->>Inv: OrderCreated
    MQ->>Pay: OrderCreated (projeção)
    MQ->>Not: OrderCreated (contato)
    Inv->>MQ: StockReserved
    MQ->>Pay: StockReserved
    Pay->>MQ: PaymentApproved
    MQ->>Ord: PaymentApproved (Paid)
    MQ->>NF: PaymentApproved
    NF->>MQ: InvoiceIssued
    MQ->>Ord: InvoiceIssued (Completed)
    MQ->>Not: InvoiceIssued (e-mail de confirmação)
```

### Falha no pagamento com compensação (coreografia)

```mermaid
sequenceDiagram
    autonumber
    participant Ord as OrderService
    participant MQ as choreography.events
    participant Inv as InventoryService
    participant Pay as PaymentService
    participant Not as NotificationService
    Ord->>MQ: OrderCreated
    MQ->>Inv: OrderCreated
    Inv->>MQ: StockReserved
    MQ->>Pay: StockReserved
    Pay->>MQ: PaymentFailed
    rect rgb(255, 235, 238)
    par cada um decide sozinho como compensar
        MQ->>Inv: PaymentFailed
        Inv->>Inv: repõe estoque
        Inv->>MQ: StockReleased
    and
        MQ->>Ord: PaymentFailed
        Ord->>Ord: Cancelled
        Ord->>MQ: OrderCancelled
    end
    end
    MQ->>Not: OrderCancelled
    Not->>Not: e-mail de cancelamento
```

Na coreografia as compensações acontecem em paralelo, sem garantia de ordem reversa. Garantir a ordem exigiria encadear eventos (ex.: Order só cancelar após `StockReleased`), o que aumenta o acoplamento entre os serviços.

### Falha na NF depois do pagamento aprovado (coreografia)

```mermaid
sequenceDiagram
    autonumber
    participant MQ as choreography.events
    participant Q as chor.invoice-service
    participant RQ as chor.invoice-service.retry (TTL 3s)
    participant DLQ as chor.invoice-service.dlq
    participant NF as InvoiceService
    MQ->>Q: PaymentApproved
    Q->>NF: entrega
    NF--xNF: Prefeitura 503 (exceção, nada é gravado)
    NF->>RQ: republica com x-retry-count=1 e ack
    RQ-->>Q: TTL expira (dead-letter de volta para a fila)
    Q->>NF: entrega (retry 1)
    NF--xNF: 503
    NF->>RQ: x-retry-count=2
    RQ-->>Q: TTL expira
    Q->>NF: entrega (retry 2)
    NF->>NF: NF emitida + Outbox(InvoiceIssued) + Inbox
    NF->>MQ: InvoiceIssued
    Note over NF,DLQ: Após MaxRetries (8) a mensagem vai para a DLQ (parking lot).<br/>POST /dlq/replay devolve à fila. Nenhum evento de estorno é emitido.
```

## 5. Comparação direta dos fluxos

### Caminho feliz

```mermaid
flowchart LR
    subgraph A["Orquestração: hub-and-spoke"]
        direction TB
        O((Orquestrador))
        O -- "1 CreateOrder" --> a1[Order]
        O -- "2 ReserveStock" --> a2[Inventory]
        O -- "3 ProcessPayment" --> a3[Payment]
        O -- "4 IssueInvoice" --> a4[Invoice]
        O -- "5 SendNotification" --> a5[Notification]
    end
    subgraph B["Coreografia: corrente de eventos"]
        direction TB
        b1[Order] -- OrderCreated --> b2[Inventory]
        b2 -- StockReserved --> b3[Payment]
        b3 -- PaymentApproved --> b4[Invoice]
        b3 -- PaymentApproved --> b1
        b4 -- InvoiceIssued --> b5[Notification]
        b4 -- InvoiceIssued --> b1
    end
```

### Caminho de falha (pagamento recusado)

```mermaid
flowchart LR
    subgraph A["Orquestração: compensação sequencial e reversa"]
        direction TB
        P1[Payment] -- PaymentFailed --> O((Orquestrador))
        O -- "1 ReleaseStock" --> I1[Inventory]
        O -- "2 CancelOrder" --> R1[Order]
        O -- "3 SendNotification" --> N1[Notification]
    end
    subgraph B["Coreografia: compensação paralela e reativa"]
        direction TB
        P2[Payment] -- PaymentFailed --> I2[Inventory]
        P2 -- PaymentFailed --> R2[Order]
        R2 -- OrderCancelled --> N2[Notification]
    end
```

## 6. Tabela de trade-offs

| Critério | Orquestração | Coreografia |
|---|---|---|
| Acoplamento técnico | Serviços desconhecem uns aos outros, mas o orquestrador conhece todos (contratos de comando/resposta). Serviços ficam "burros" e reutilizáveis. | Nenhum ponto conhece o fluxo inteiro, mas cada serviço conhece os eventos de outros (ex.: Inventory depende de `PaymentFailed`). Mudar um evento afeta vários consumidores. |
| Acoplamento temporal | Baixo, por ser assíncrono via broker. O orquestrador precisa estar no ar para a saga progredir, mas as respostas ficam na fila e são processadas quando ele volta. | Baixo. Cada passo só depende do broker e do próximo consumidor, e não há um processo central que precise estar no ar. |
| Rastreabilidade | Alta. `GET /sagas/{id}` devolve status, passo atual, tentativas e uma timeline completa vinda de um único banco. | Baixa sem ferramentas extras. O estado está espalhado em 5 bancos e é preciso reconstruí-lo (script `trace()`), com tracing distribuído (OpenTelemetry) ou event store. |
| SPOF | O orquestrador é um ponto crítico. É mitigado com estado persistido, Outbox e réplicas (o reply handler usa concorrência otimista e o Outbox usa `SKIP LOCKED`). | Não há SPOF de aplicação. O broker continua sendo SPOF de infraestrutura nos dois modelos. |
| Risco de *God Service* | Alto. A tentação é colocar regra de negócio no orquestrador (validações, cálculos). Nesta PoC ele só decide o próximo passo, e as regras de negócio ficam nos serviços. | Baixo para um serviço específico. Em compensação, a lógica do fluxo fica espalhada e implícita, e ninguém a enxerga inteira. |
| Complexidade de debugging | Menor. A lógica da saga fica numa máquina de estados pura, testada sem broker nem banco. | Maior. Exige correlacionar logs de vários serviços por `CorrelationId`. Ordem de eventos, duplicatas e consistência eventual (ex.: `StockReserved` chegando antes da projeção de `OrderCreated`) só aparecem em execução. |
| Necessidade de documentação | Moderada. A ordem dos passos, o tipo de cada um e as compensações ficam em `CheckoutSagaDefinition`, exposta em `GET /saga-definition`. | Alta. Sem um mapa "quem publica/quem consome" (tabela e diagramas acima, AsyncAPI, Event Storming) ninguém sabe o fluxo completo. |
| Política de retry/compensação | Central e uniforme (backoff exponencial, `MaxAttempts`, intervenção manual, `/resume`). | Descentralizada: cada consumidor configura a sua (fila de retry/TTL/DLQ). Mais flexível, menos consistente. |
| Ordem das compensações | Garantida (pilha reversa). | Não garantida (paralela). Exige encadeamento explícito se a ordem importar. |
| Evolução (novo passo) | Alterar a definição da saga num único lugar. | Criar um novo consumidor/evento. É fácil adicionar reações, mas difícil alterar a sequência. |
| Quando preferir | Fluxos longos, com regras de compensação e pivô bem definidas, que precisam de auditoria (pagamentos, checkout, onboarding). | Fluxos simples, poucos participantes, alta autonomia de times e reações "fire-and-forget" (notificações, projeções, analytics). |

## 7. Como executar

### Pré-requisitos

* Docker + Docker Compose v2
* (opcional, para rodar testes e serviços fora do Docker) .NET SDK 10
* `bash` e `curl` para os scripts. Não precisa de `jq`.

### Subindo

```bash
# Os dois módulos lado a lado (infra + 11 serviços)
docker compose --profile all up -d --build

# Ou apenas um módulo
docker compose --profile orchestration up -d --build
docker compose --profile choreography up -d --build

# Logs (ótimo para ver a saga acontecendo)
docker compose --profile all logs -f orch-orchestrator
docker compose --profile all logs -f chor-order chor-inventory chor-payment chor-invoice chor-notification

# Derrubar tudo e apagar os bancos
docker compose --profile all down -v
```

O primeiro build leva de 2 a 4 minutos (compila os 11 serviços numa imagem única). Os serviços criam os próprios bancos e tabelas na inicialização (`EnsureCreated`) e o Inventory carrega o estoque inicial.

| URL | O quê |
|---|---|
| http://localhost:15672 | RabbitMQ Management (usuário `saga`, senha `saga`): filas, retry, DLQ |
| `localhost:55432` | PostgreSQL (`saga`/`saga`), um banco por serviço |
| http://localhost:5100 | CheckoutOrchestrator |
| http://localhost:5101 a 5105 | Serviços da orquestração |
| http://localhost:5201 a 5205 | Serviços da coreografia |

### Endpoints principais

| Módulo | Método e rota | Descrição |
|---|---|---|
| A | `POST :5100/checkout` | Inicia a saga. Body: `customerId, email, sku, quantity, amount, cardToken` |
| A | `GET :5100/sagas/{sagaId}` | Estado + timeline da saga |
| A | `GET :5100/sagas` | Últimas sagas |
| A | `POST :5100/sagas/{sagaId}/resume` | Retoma saga em `RequiresManualIntervention` |
| A | `GET :5100/saga-definition` | Classificação das etapas |
| B | `POST :5201/orders` | Inicia a saga coreografada (mesmo body) |
| B | `GET :5201/orders/{orderId}` | Status do pedido |
| B | `GET :5201/outbox`, `GET :5202/outbox` | Inspeciona o Outbox (pendente/publicado/tentativas) |
| B | `POST :5204/dlq/replay`, `POST :5205/dlq/replay` | Redrive da DLQ |
| A/B | `GET /stock`, `/reservations/{orderId}`, `/payments/{orderId}`, `/invoices/{orderId}`, `/notifications?orderId=` | Consulta por serviço |
| A/B | `POST/DELETE /chaos/prefeitura` (Invoice), `/chaos/email` (Notification) | Injeção de falhas |

## 8. Simulando os cenários

### Opção 1: scripts (bash + curl)

```bash
./scripts/demo-orchestration.sh            # roda os cenários 1, 2 e 3
./scripts/demo-orchestration.sh sucesso
./scripts/demo-orchestration.sh falha-pagamento
./scripts/demo-orchestration.sh falha-nf
./scripts/demo-orchestration.sh nf-esgotada  # extra: tentativas esgotadas -> intervenção manual -> /resume

./scripts/demo-choreography.sh             # cenários 1, 2 e 3
./scripts/demo-choreography.sh falha-nf
```

### Opção 2: arquivos `.http`

[`requests/orchestration.http`](requests/orchestration.http) e [`requests/choreography.http`](requests/choreography.http) funcionam com REST Client (VS Code) ou com o HTTP Client do JetBrains/Rider e encadeiam as variáveis (`sagaId`, `orderId`) automaticamente.

### Opção 3: curl manual

#### (1) Compra com sucesso

```bash
# Orquestração
curl -s -X POST localhost:5100/checkout -H 'Content-Type: application/json' \
  -d '{"customerId":"cliente-42","email":"c42@example.com","sku":"PS5","quantity":1,"amount":4499.90,"cardToken":"tok_visa"}'
curl -s localhost:5100/sagas/<sagaId>          # status=Completed + timeline

# Coreografia
curl -s -X POST localhost:5201/orders -H 'Content-Type: application/json' \
  -d '{"customerId":"cliente-42","email":"c42@example.com","sku":"PS5","quantity":1,"amount":4499.90,"cardToken":"tok_visa"}'
curl -s localhost:5201/orders/<orderId>        # Pending -> Paid -> Completed
```

#### (2) Falha de pagamento com rollback compensatório

```bash
curl -s -X POST localhost:5100/checkout -H 'Content-Type: application/json' \
  -d '{"customerId":"cliente-42","email":"c42@example.com","sku":"PS5","quantity":2,"amount":8999.80,"cardToken":"tok_declined"}'
curl -s localhost:5100/sagas/<sagaId>                 # Compensated: ReleaseStock -> CancelOrder
curl -s localhost:5102/reservations/<orderId>         # status=Released
curl -s localhost:5102/stock                          # estoque reposto

# Coreografia: mesmo body em :5201/orders, depois:
curl -s localhost:5201/orders/<orderId>               # Cancelled
curl -s localhost:5202/reservations/<orderId>         # Released
```

#### (3) Falha na emissão da NF após pagamento aprovado (retry)

```bash
curl -s -X POST localhost:5104/chaos/prefeitura -H 'Content-Type: application/json' -d '{"failNext":3}'
curl -s -X POST localhost:5100/checkout -H 'Content-Type: application/json' \
  -d '{"customerId":"cliente-42","email":"c42@example.com","sku":"PS5","quantity":1,"amount":4499.90,"cardToken":"tok_visa"}'
curl -s localhost:5100/sagas/<sagaId>     # 3 falhas com backoff 2s/4s/8s, depois NF emitida, depois Completed
curl -s localhost:5104/invoices/<orderId> # 4 tentativas registradas
curl -s localhost:5103/payments/<orderId> # Approved (nunca estornado)

# Coreografia (retry via fila com TTL de 3s):
curl -s -X POST localhost:5204/chaos/prefeitura -H 'Content-Type: application/json' -d '{"failNext":3}'
curl -s -X POST localhost:5201/orders -H 'Content-Type: application/json' -d '{...mesmo body...}'
curl -s localhost:5204/invoices/<orderId> # failedAttemptsBeforeSuccess=3
```

Saída real do cenário 3 na orquestração (`GET /sagas/{id}` → `timeline`):

```
• [Pivot] Pagamento c6a57189-... aprovado
• Enviando comando IssueInvoice
• [Retryable] IssueInvoice falhou (tentativa 1/6): Webservice da prefeitura indisponível (HTTP 503). Próxima tentativa em 2s. Nenhuma compensação será disparada.
• Retry: tentativa 2/6 de IssueInvoice
• [Retryable] IssueInvoice falhou (tentativa 2/6): ... Próxima tentativa em 4s. Nenhuma compensação será disparada.
• Retry: tentativa 3/6 de IssueInvoice
• [Retryable] IssueInvoice falhou (tentativa 3/6): ... Próxima tentativa em 8s. Nenhuma compensação será disparada.
• Retry: tentativa 4/6 de IssueInvoice
• [Retryable] Nota fiscal NFSe-2026-438202 emitida (tentativa 4)
• Enviando comando SendNotification
• Saga CONCLUÍDA com sucesso
```

## 9. Experimentos de resiliência

### Queda do orquestrador no meio da saga

O `PaymentService` tem 1,5 s de latência simulada para dar tempo de derrubar o orquestrador:

```bash
curl -s -X POST localhost:5100/checkout -H 'Content-Type: application/json' \
  -d '{"customerId":"c1","email":"c1@x.com","sku":"PS5","quantity":1,"amount":100,"cardToken":"tok_visa"}'
docker compose --profile all kill orch-orchestrator     # logo em seguida
# o PaymentService aprova e a resposta fica parada em orch.checkout-orchestrator.replies (veja na UI do RabbitMQ)
docker compose --profile all start orch-orchestrator
curl -s localhost:5100/sagas/<sagaId>                   # continua de onde parou e termina em Completed
```

### Broker fora do ar (Outbox)

```bash
docker compose --profile all stop rabbitmq
curl -s -X POST localhost:5201/orders -H 'Content-Type: application/json' \
  -d '{"customerId":"c2","email":"c2@x.com","sku":"PS5","quantity":1,"amount":100,"cardToken":"tok_visa"}'
curl -s localhost:5201/outbox      # OrderCreated com processedAt=null, attempts crescendo
docker compose --profile all start rabbitmq
curl -s localhost:5201/orders/<orderId>   # em poucos segundos: Completed
```

O pedido é aceito e gravado mesmo com o broker fora, e o evento é publicado quando ele volta. Os consumidores dos outros serviços reconectam sozinhos (automatic recovery do RabbitMQ.Client).

### Prefeitura fora por muito tempo
* Orquestração: `./scripts/demo-orchestration.sh nf-esgotada`. Após 6 tentativas (backoff de 2, 4, 8, 16 e 30 s) a saga vai para `RequiresManualIntervention` e o log registra *"Pagamento PERMANECE APROVADO"*. Com `DELETE /chaos/prefeitura` seguido de `POST /sagas/{id}/resume`, ela termina em `Completed`.
* Coreografia: `{"outage":true}`. Após 8 retries a mensagem cai em `chor.invoice-service.dlq`. Com `DELETE /chaos/prefeitura` seguido de `POST :5204/dlq/replay`, o pedido termina em `Completed`.

## 10. Testes automatizados

```bash
dotnet test SagaPoC.slnx
```

Não precisam de Docker: a máquina de estados é pura e os handlers são testados com EF Core InMemory e um publisher fake.

### `Orchestration.Tests` (22 testes)

| Teste | Valida |
|---|---|
| `Definition_classifies_steps_explicitly` | Compensáveis antes do pivô, retentáveis depois, e nenhum pivô/retentável tem compensação |
| `Happy_path_walks_all_steps_and_completes` | Sequência de comandos e transições até `Completed` |
| `Payment_failure_compensates_in_reverse_order_release_stock_then_cancel_order` | `ReleaseStock` antes de `CancelOrder`, depois notificação de cancelamento e `Compensated` |
| `Out_of_stock_compensates_only_the_order` | Compensa apenas o que foi concluído |
| `Invoice_failure_after_pivot_schedules_retry_with_exponential_backoff_and_never_compensates` | Backoff de 2 s, 4 s, ..., sem compensação, termina em `Completed` |
| `Invoice_retries_exhausted_requires_manual_intervention_and_keeps_payment` | `RequiresManualIntervention`, pagamento mantido, só comandos `IssueInvoice` emitidos, `/resume` |
| `Compensation_after_pivot_is_structurally_forbidden` | Exceção ao tentar compensar após o pivô |
| `Duplicate_or_stale_replies_are_ignored` | Idempotência de respostas duplicadas/atrasadas |
| `Missing_reply_triggers_resend_of_the_same_command_after_timeout` | Recuperação por timeout |
| `Terminal_saga_ignores_everything` | Estados finais são absorventes |
| `Backoff_is_exponential_and_capped` (×6) | Política de backoff |
| `Pivot_payment_is_charged_only_once_even_if_command_is_resent` | Pivô idempotente (sem cobrança dupla) |
| `Declined_card_replies_payment_failed` (×2) | Regras do gateway fake |
| `Release_stock_compensation_restores_units_and_is_idempotent` | Compensação de estoque idempotente |
| `Out_of_stock_is_recorded_so_resends_give_the_same_answer` | Rejeição registrada: reenvio tardio não reserva |
| `Invoice_failure_only_replies_failed_and_success_on_retry_issues_once` | Serviço retentável não decide a política e emite a NF uma única vez |

### `Choreography.Tests` (13 testes)

| Teste | Valida |
|---|---|
| `Placing_an_order_writes_order_and_OrderCreated_to_outbox_atomically_without_publishing` | Outbox: pedido e evento no mesmo commit, nada publicado diretamente |
| `PaymentFailed_cancels_the_order_and_emits_OrderCancelled` | Compensação no Order |
| `StockOutOfStock_cancels_the_order` | Cancelamento por falta de estoque |
| `Order_transitions_Pending_Paid_Completed_and_cannot_be_cancelled_after_payment` | Transições e proteção pós-pivô |
| `Duplicate_event_is_processed_once_thanks_to_the_inbox` | Inbox (redelivery) |
| `OrderCreated_with_stock_reserves_and_emits_StockReserved_in_the_same_transaction` | Outbox no Inventory |
| `OrderCreated_without_stock_emits_StockOutOfStock_and_keeps_stock_untouched` | Caminho sem estoque |
| `PaymentFailed_compensates_by_releasing_the_reservation` | Compensação de estoque (idempotente) |
| `StockReserved_charges_using_local_projection_and_emits_outcome_via_outbox` | Pivô coreografado via Outbox |
| `StockReserved_before_projection_fails_so_broker_retries_later` | Consistência eventual: retry |
| `Prefeitura_down_throws_for_broker_retry_and_never_emits_compensation` | Retentável: nada é gravado na falha, sucesso no retry, nenhum estorno |
| `Outbox_processor_publishes_pending_messages_and_marks_them_processed` | Worker do Outbox e `MessageId` estável |
| `Outbox_keeps_message_pending_when_broker_is_down_and_delivers_later` | Broker fora: mensagem pendente, entregue depois |

## 11. Decisões de projeto e simplificações da PoC

### Decisões
* RabbitMQ.Client puro (sem MassTransit/NServiceBus), para deixar Outbox, Inbox, retry e DLQ explícitos e didáticos. Em produção, um framework maduro faz isso de graça.
* Comandos/respostas assíncronos na orquestração (e não HTTP síncrono): o orquestrador sobrevive à indisponibilidade dos serviços e vice-versa.
* Máquina de estados pura (`CheckoutSagaStateMachine`): recebe estado e estímulo, devolve comandos. Toda a lógica da saga é testável sem infraestrutura.
* Idempotência por chave de negócio (`OrderId`) nos serviços orquestrados, que permite ao orquestrador reenviar comandos com segurança. Na coreografia a idempotência é por `MessageId` (Inbox) somada à verificação de estado.
* Projeções locais na coreografia (Payment guarda os dados de cobrança e Notification guarda o contato a partir de `OrderCreated`), evitando que o token do cartão "atravesse" o Inventory.

### Simplificações (o que mudaria em produção)
* Um único servidor PostgreSQL com 11 bancos (em produção: instâncias e credenciais separadas por serviço).
* `EnsureCreated` em vez de migrations.
* Consumidores com `prefetch = 1` (processamento sequencial por fila).
* Retry da coreografia com atraso fixo (uma fila TTL). Backoff exponencial exigiria várias filas de atraso ou o plugin *delayed message exchange*.
* Sem autenticação, sem OpenTelemetry/tracing distribuído (seria o primeiro passo para atacar a rastreabilidade na coreografia), sem limpeza periódica de Outbox/Inbox.
* O `cardToken` trafega em eventos/comandos. Num cenário real seria um token do PSP de uso único.
* "Prefeitura" e "provedor de e-mail" são fakes controlados pelo `ChaosSwitch` (estado em memória, por instância).

## 12. Troubleshooting

| Sintoma | Causa / solução |
|---|---|
| `failed to add the host (vethX) <=> sandbox (vethY) pair interfaces: operation not supported` ao subir containers | O kernel foi atualizado e a máquina não foi reiniciada, então o módulo `veth` da versão em execução não existe mais em `/lib/modules`. Reinicie a máquina. |
| `NETSDK1226: Prune Package data not found ... Microsoft.AspNetCore.App` ao compilar localmente | Distribuições que não instalam o targeting pack do ASP.NET (ex.: Arch: `aspnet-targeting-pack`). O `Directory.Build.props` já define `AllowMissingPrunePackageData=true`. |
| Porta 5672/15672/55432 em uso | Ajuste o mapeamento `ports:` no `docker-compose.yml`. |
| Serviço reinicia em loop no início | Normal nos primeiros segundos: ele aguarda RabbitMQ/PostgreSQL (há retry de conexão e `depends_on: service_healthy`). |
| Rodar um serviço fora do Docker | `docker compose up -d rabbitmq postgres` e depois `ConnectionStrings__Database="Host=localhost;Port=55432;Database=orch_saga;Username=saga;Password=saga" RabbitMq__User=saga RabbitMq__Password=saga dotnet run --project orchestration/src/Orchestration.Orchestrator --urls http://localhost:5100`. A connection string é obrigatória (não há default no código); o RabbitMQ aponta para `localhost:5672` por padrão. |
