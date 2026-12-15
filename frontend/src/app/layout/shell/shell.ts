import { Component, inject, OnDestroy } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { SidebarComponent } from '../sidebar/sidebar';
import { EventsService } from '../../core/events.service';

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, SidebarComponent],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell implements OnDestroy {
  private readonly events = inject(EventsService);

  constructor() {
    this.events.start();
  }

  ngOnDestroy(): void {
    this.events.stop();
  }
}
