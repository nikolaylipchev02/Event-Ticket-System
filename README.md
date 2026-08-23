# Event Ticket System

Event Ticket System is a .NET 10 microservices project for browsing events, creating bookings, managing user preferences, and receiving notifications. It is structured as a small distributed system with separate backend services, a Razor Pages frontend, PostgreSQL persistence, Kafka messaging, Redis caching, and basic observability tooling.

## Overview

The repository is split into a frontend plus several focused backend services:

- `Frontend` provides the user interface.
- `UserService` handles registration, login, and token generation.
- `EventService` manages the event catalog.
- `BookingService` manages ticket bookings and cancellations.
- `PreferenceService` stores user event preferences.
- `NotificationService` stores and delivers notifications.
- `SharedContracts` and `MessagingContracts` contain shared types used across services.

## Architecture

The system follows a service-based design where each backend is responsible for its own part of the domain and its own data.

- The frontend communicates with backend APIs over HTTP.
- Authentication is based on JWT tokens issued by `UserService`.
- Services exchange important domain events through Kafka.
- `EventService` uses Redis to improve read performance.
- Prometheus and Grafana are included for metrics and monitoring.

In practice, this means event creation, booking, preference matching, and notification delivery are separated into smaller services instead of being handled in one application.

## Main features

- User registration and login
- Event listing, filtering, creation, update, and deletion
- Ticket booking and booking cancellation
- User preferences by city and category
- Notifications for booking activity and matching events
- Shared infrastructure for messaging, caching, and monitoring

## Authentication and communication

The project uses JWT-based authentication for user-specific operations. The frontend stores the access token and forwards it when calling protected backend endpoints.

Communication between services is a mix of:

- direct HTTP requests for synchronous operations
- Kafka integration events for asynchronous updates

This keeps the user-facing flow simple while allowing services to react to changes without being tightly coupled.

## Tech stack

- .NET 10 / ASP.NET Core
- Razor Pages for the frontend
- Entity Framework Core with PostgreSQL
- Kafka via `Confluent.Kafka`
- Redis via `Microsoft.Extensions.Caching.StackExchangeRedis`
- OpenTelemetry metrics
- Prometheus and Grafana

## Local setup

- .NET 10 SDK
- PostgreSQL
- Docker

### Infrastructure services

The included `docker-compose.yml` starts the supporting infrastructure used by the system:

```bash
docker compose up -d
```

Services exposed by compose:

- Kafka: `localhost:9092`
- Redis: `localhost:6379`
- Prometheus: `localhost:9090`
- Grafana: `localhost:3000` (`admin` / `admin`)

PostgreSQL is not started by the compose file and needs to be available separately.

### Configuration

The repository does not include database connection strings or JWT signing keys. Backend projects are set up to use local secrets/configuration, so you will need to provide those before running the services.

At minimum, configure:

- `ConnectionStrings:UserServiceDbConnection`
- `ConnectionStrings:EventServiceDbConnection`
- `ConnectionStrings:BookingServiceDbConnection`
- `ConnectionStrings:NotificationServiceDbConnection`
- `ConnectionStrings:PreferenceServiceDbConnection`
- `ConnectionStrings:Redis`

JWT-enabled services also need `Jwt:Key`.

Default local URLs from the launch profiles are:

- Frontend: `http://localhost:5080`
- UserService: `http://localhost:5021`
- BookingService: `http://localhost:5045`
- NotificationService: `http://localhost:5062`
- EventService: `http://localhost:5076`
- PreferenceService: `http://localhost:5176`

### Run the application

Build the solution:

```bash
dotnet build EventTicketSystem.slnx
```

Run the applications in separate terminals:

```bash
dotnet run --project UserService
dotnet run --project EventService
dotnet run --project BookingService
dotnet run --project PreferenceService
dotnet run --project NotificationService
dotnet run --project Frontend
```

Then open `http://localhost:5080` in the browser.

## Project structure

```text
BookingService/
EventService/
Frontend/
MessagingContracts/
NotificationService/
Observability/
PreferenceService/
SharedContracts/
UserService/
docker-compose.yml
EventTicketSystem.slnx
```
