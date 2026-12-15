package com.psdtechnologies.psdvpnpro.ui

import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.core.content.ContextCompat
import androidx.recyclerview.widget.DiffUtil
import androidx.recyclerview.widget.ListAdapter
import androidx.recyclerview.widget.RecyclerView
import com.psdtechnologies.psdvpnpro.R
import com.psdtechnologies.psdvpnpro.data.ServerLocation
import com.psdtechnologies.psdvpnpro.databinding.ItemServerBinding

class ServerAdapter(
    private var selectedServerId: String,
    private val onServerSelected: (ServerLocation) -> Unit
) : ListAdapter<ServerLocation, ServerAdapter.ServerViewHolder>(DiffCallback) {

    fun setSelectedServerId(serverId: String) {
        if (selectedServerId == serverId) return
        val previousId = selectedServerId
        selectedServerId = serverId
        for (i in 0 until itemCount) {
            val id = getItem(i).id
            if (id == previousId || id == selectedServerId) {
                notifyItemChanged(i)
            }
        }
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): ServerViewHolder {
        val binding = ItemServerBinding.inflate(
            LayoutInflater.from(parent.context),
            parent,
            false
        )
        return ServerViewHolder(binding)
    }

    override fun onBindViewHolder(holder: ServerViewHolder, position: Int) {
        holder.bind(getItem(position), getItem(position).id == selectedServerId)
    }

    inner class ServerViewHolder(
        private val binding: ItemServerBinding
    ) : RecyclerView.ViewHolder(binding.root) {

        fun bind(server: ServerLocation, isSelected: Boolean) {
            binding.tvCountryCode.text = server.countryCode
            binding.tvServerName.text = server.displayTitle()
            binding.tvServerDetails.text = "${server.latencyMs} ms | Load ${server.loadPercent}%"
            binding.tvSelectedTag.visibility = if (isSelected) View.VISIBLE else View.GONE

            val strokeColor = if (isSelected) {
                ContextCompat.getColor(binding.root.context, R.color.psd_primary)
            } else {
                ContextCompat.getColor(binding.root.context, R.color.psd_surface_variant)
            }
            binding.cardServer.strokeColor = strokeColor
            binding.cardServer.strokeWidth = if (isSelected) 3 else 1

            binding.root.setOnClickListener {
                onServerSelected(server)
            }
        }
    }

    companion object {
        private val DiffCallback = object : DiffUtil.ItemCallback<ServerLocation>() {
            override fun areItemsTheSame(oldItem: ServerLocation, newItem: ServerLocation): Boolean {
                return oldItem.id == newItem.id
            }

            override fun areContentsTheSame(oldItem: ServerLocation, newItem: ServerLocation): Boolean {
                return oldItem == newItem
            }
        }
    }
}
